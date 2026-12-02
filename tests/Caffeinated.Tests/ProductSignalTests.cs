using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Decision D-3 of the 1.0 roadmap: the signals of the product standards (spot frequencies, linear
/// steps, FM, slow pulse) and templates for the standards that the lab runs. Also the dwell and step
/// rules of the basic standards (S-8) and the scope-of-accreditation statement (R-13).
/// </summary>
public class ProductSignalTests
{
    // ── frequencies ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Linear_steps_include_the_stop_and_do_not_accumulate_rounding()
    {
        Assert.Equal(new[] { 80e6, 85e6, 90e6, 95e6, 100e6 }, FrequencyList.LinearSteps("x", 80e6, 100e6, 5e6).PointsHz);
        Assert.Equal(new[] { 80e6, 85e6, 90e6, 95e6, 97e6 }, FrequencyList.LinearSteps("x", 80e6, 97e6, 5e6).PointsHz);
        var fine = FrequencyList.LinearSteps("x", 1e9, 2e9, 1e6).PointsHz;
        Assert.Equal(1001, fine.Count);
        Assert.Equal(1.5e9, fine[500]); // the 500th step is exact, without the error of 500 additions
        Assert.Throws<ArgumentException>(() => FrequencyList.LinearSteps("x", 80e6, 1e9, 10e3)); // 92 000 points
        Assert.Throws<ArgumentException>(() => FrequencyList.LinearSteps("x", 80e6, 1e9, double.NaN));
    }

    [Fact]
    public void Spot_lists_are_sorted_each_frequency_once_and_refuse_nonsense()
    {
        Assert.Equal(new[] { 385e6, 450e6, 710e6 }, FrequencyList.Spots("x", new[] { 710e6, 385e6, 450e6, 385e6 * (1 + 1e-9) }).PointsHz);
        Assert.Throws<ArgumentException>(() => FrequencyList.Spots("x", Array.Empty<double>()));
        Assert.Throws<ArgumentException>(() => FrequencyList.Spots("x", new[] { 385e6, 0 }));
        Assert.Throws<ArgumentException>(() => FrequencyList.Spots("x", new[] { double.NaN }));
    }

    [Fact]
    public void A_spot_band_spans_its_list_whatever_its_start_and_stop_say()
    {
        var band = new BandSegment { Stepping = FrequencyStepping.List, SpotFrequenciesHz = { 2450e6, 1720e6 }, StartHz = 1, StopHz = 2 };
        Assert.Equal(1720e6, band.LowestHz);
        Assert.Equal(2450e6, band.HighestHz);
        Assert.Equal(new[] { 1720e6, 2450e6 }, band.Frequencies().PointsHz);
        Assert.Contains("2 spot frequencies: 1720, 2450 MHz", band.DescribeFrequencies());
    }

    [Fact]
    public void A_template_saved_before_stepping_existed_loads_as_log_steps_and_a_list_round_trips()
    {
        var dir = Directory.CreateTempSubdirectory("caffeinated-steps").FullName;
        try
        {
            var legacy = Path.Combine(dir, "old.template.json");
            File.WriteAllText(legacy, """{ "Name": "old", "Segments": [ { "Name": "s", "StartHz": 80000000, "StopHz": 100000000, "StepPercent": 1 } ] }""");
            Assert.Equal(FrequencyStepping.Logarithmic, JsonStore.Load<TestTemplate>(legacy).Segments[0].Stepping);

            var t = TemplatePresets.Create(TemplatePresets.Find("iec-60601-1-2-table9")!);
            var path = Path.Combine(dir, "t9.template.json");
            JsonStore.Save(path, t);
            Assert.Contains("\"List\"", File.ReadAllText(path));
            var back = JsonStore.Load<TestTemplate>(path);
            Assert.Equal(t.Segments.SelectMany(s => s.SpotFrequenciesHz), back.Segments.SelectMany(s => s.SpotFrequenciesHz));
            Assert.True(back.Segments[1].Modulation!.IsFm);
            Assert.Equal(t.Source, back.Source);
        }
        finally { Directory.Delete(dir, true); }
    }

    // ── signals ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Slow_pulse_and_FM_describe_themselves_and_need_no_headroom()
    {
        var p18 = Modulation.Pulse(18, 50);
        Assert.True(p18.IsPulse);
        Assert.Equal(0.5, p18.PulseDutyCycle, 6);
        Assert.Equal(1.0 / 18, p18.CycleSeconds, 6);
        Assert.Equal("PM 27.778 ms on / 55.556 ms period (18 Hz, 50 %)", p18.Describe());
        Assert.Equal("PM 500 ms on / 1 s period (1 Hz, 50 %)", Modulation.Pulse(1, 50).Describe());
        Assert.True(Modulation.Pulse(18, 50).SameAs(p18));

        var fm = Modulation.Fm(5000, 1000);
        Assert.True(fm.IsFm);
        Assert.False(fm.IsAm);
        Assert.False(fm.IsPulse);
        Assert.Equal(1.0, fm.PeakPowerFactor);
        Assert.Equal(0.0, fm.CarrierOffsetDb);
        Assert.Equal("FM ±5 kHz deviation, 1 kHz sine", fm.Describe());
        Assert.Empty(fm.Problems());
        Assert.NotEmpty(Modulation.Fm(0, 1000).Problems());
        Assert.False(fm.SameAs(Modulation.Iec61000_4_3())); // same rate, different signal
        Assert.False(fm.SameAs(Modulation.Fm(10000, 1000)));
    }

    // ── the basic standards' own rules (S-8) ────────────────────────────────────────────────

    [Theory]
    [InlineData("IEC 61000-4-3", StandardFamily.Iec61000_4_3)]
    [InlineData("EN 61000-4-3:2006+A2:2010", StandardFamily.Iec61000_4_3)]
    [InlineData("EN IEC 61000-4-3:2020", StandardFamily.Iec61000_4_3)]
    [InlineData("AS/NZS 61000.4.3", StandardFamily.Iec61000_4_3)]
    [InlineData("KS C 9610-4-3", StandardFamily.Iec61000_4_3)]
    [InlineData("ISO 11452-2", StandardFamily.Iso11452)]
    [InlineData("IEC 60601-1-2:2014", StandardFamily.None)]
    [InlineData("CISPR 35:2016", StandardFamily.None)]
    [InlineData("Caffeinated EMC simulation (not a standard test)", StandardFamily.None)]
    public void The_family_is_the_standard_the_template_names_first(string standard, StandardFamily family) =>
        Assert.Equal(family, StandardRules.FamilyOf(standard));

    [Fact]
    public void Step_rules_follow_IEC_8_4_and_the_ISO_table()
    {
        var iec = StandardFamily.Iec61000_4_3;
        Assert.Empty(StandardRules.OversizedSteps(iec, FrequencyStepping.Logarithmic, FrequencyList.LogSteps("x", 80e6, 1e9, 1).PointsHz));
        Assert.NotEmpty(StandardRules.OversizedSteps(iec, FrequencyStepping.Logarithmic, FrequencyList.LogSteps("x", 80e6, 1e9, 2).PointsHz));
        // linear: 1 % of the preceding frequency — 0.8 MHz at 80 MHz
        Assert.Empty(StandardRules.OversizedSteps(iec, FrequencyStepping.Linear, FrequencyList.LinearSteps("x", 80e6, 100e6, 0.8e6).PointsHz));
        Assert.NotEmpty(StandardRules.OversizedSteps(iec, FrequencyStepping.Linear, FrequencyList.LinearSteps("x", 80e6, 100e6, 1e6).PointsHz));

        var iso = StandardFamily.Iso11452;
        // Table 2: 5 % to 400 MHz, 2 % above; linear 5 MHz to 200 MHz, 10 MHz to 400
        Assert.Empty(StandardRules.OversizedSteps(iso, FrequencyStepping.Logarithmic, FrequencyList.LogSteps("x", 80e6, 400e6, 5).PointsHz));
        Assert.NotEmpty(StandardRules.OversizedSteps(iso, FrequencyStepping.Logarithmic, FrequencyList.LogSteps("x", 400e6, 1e9, 5).PointsHz));
        Assert.Empty(StandardRules.OversizedSteps(iso, FrequencyStepping.Linear, FrequencyList.LinearSteps("x", 80e6, 200e6, 5e6).PointsHz));
        Assert.NotEmpty(StandardRules.OversizedSteps(iso, FrequencyStepping.Linear, FrequencyList.LinearSteps("x", 80e6, 200e6, 6e6).PointsHz));

        // a spot list is not a sweep: the product standard named each frequency
        Assert.Empty(StandardRules.OversizedSteps(iec, FrequencyStepping.List, new[] { 1800e6, 2600e6, 3500e6 }));
        Assert.Empty(StandardRules.OversizedSteps(StandardFamily.None, FrequencyStepping.Logarithmic, new[] { 80e6, 800e6 }));
    }

    [Fact]
    public void A_template_that_names_a_basic_standard_is_held_to_its_dwell_and_steps()
    {
        var world = new TestWorld(); // 10 ms dwell, 5 % steps: satisfactory for a fixture, not for IEC 61000-4-3
        world.Template.Standard = "IEC 61000-4-3";
        var plan = world.BuildPlan();
        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("IEC 61000-4-3 8.3"));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("IEC 61000-4-3 8.4"));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("every position is vertical"));

        world = new TestWorld();
        world.Template.Standard = "ISO 11452-2";
        world.Template.DwellSeconds = 0.5;
        Assert.Contains(world.BuildPlan().Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("ISO 11452-1 4.5"));

        // a lab procedure, named as such, runs — and the report prints the name
        world = new TestWorld();
        world.Template.Standard = "Lab procedure RI-07 (deviation from IEC 61000-4-3: 5 % steps)";
        Assert.True(world.BuildPlan().IsRunnable);
    }

    // ── spot frequencies, FM and slow pulse through the plan and the generator ──────────────

    private static void UseSpots(TestWorld world, params int[] calIndices)
    {
        var s = world.Template.Segments[0];
        s.Stepping = FrequencyStepping.List;
        s.SpotFrequenciesHz = calIndices.Select(i => world.Cal.Points[i].FrequencyHz).ToList();
    }

    [Fact]
    public async Task A_spot_list_runs_exactly_its_frequencies()
    {
        var world = new TestWorld();
        UseSpots(world, 3, 1);
        var plan = world.BuildPlan();
        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));
        Assert.Equal(new[] { world.Cal.Points[1].FrequencyHz, world.Cal.Points[3].FrequencyHz }, plan.Points.Select(p => p.FrequencyHz));

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(plan, new TestSession { Operator = "test" });
        Assert.Equal("completed", session.Outcome);
        Assert.Equal(2, session.Points.Count);
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict));
    }

    [Fact]
    public async Task An_FM_band_arms_FM_from_the_internal_generator_and_reads_it_back_before_RF()
    {
        var world = new TestWorld();
        world.GenProfile.Quirks["fmModulator"] = "true";
        world.Template.Segments[0].Modulation = Modulation.Fm(5000, 1000);
        var gen = world.Bench.GetInstrument("gen");
        gen.Handle("FM:SOUR EXT"); // a different program left it on the external input

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        var log = gen.CommandLog;
        var firstOn = log.IndexOf("OUTP ON");
        foreach (var cmd in new[] { "FM:SOUR INT", "FM:DEV 5000", "FM:INT:FREQ 1000", "FM:STAT OFF", "FM:STAT?" })
            Assert.True(log.IndexOf(cmd) is >= 0 and var at && at < firstOn, $"{cmd} before RF");
        Assert.Contains("FM:STAT ON", log);
        Assert.DoesNotContain("AM:STAT ON", log);
        Assert.Equal("INT", world.Bench.FmSource);
        Assert.False(world.Bench.FmOn);
        Assert.All(session.Points, p => Assert.StartsWith("FM", p.Modulation));
    }

    [Fact]
    public void FM_is_refused_on_a_generator_that_does_not_declare_it()
    {
        var world = new TestWorld();
        world.Template.Segments[0].Modulation = Modulation.Fm(5000, 1000);
        Assert.Contains(world.BuildPlan().Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("fmModulator=true"));

        using var gen = world.NewGenerator();
        gen.Connect();
        Assert.Throws<SafetyException>(() => gen.ConfigureModulation(Modulation.Fm(5000, 1000)));
        Assert.DoesNotContain(world.Bench.GetInstrument("gen").CommandLog, c => c.StartsWith("FM"));
    }

    [Fact]
    public async Task FM_left_on_by_another_program_is_switched_off_before_an_AM_run()
    {
        var world = new TestWorld();
        world.GenProfile.Quirks["fmModulator"] = "true";
        var gen = world.Bench.GetInstrument("gen");
        gen.Handle("FM:STAT ON");
        gen.CommandLog.Clear();

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.True(gen.CommandLog.IndexOf("FM:STAT OFF") < gen.CommandLog.IndexOf("OUTP ON"));
        Assert.False(world.Bench.FmOn);
    }

    [Fact]
    public async Task A_slow_pulse_needs_a_dwell_of_at_least_one_period_and_then_runs()
    {
        var world = new TestWorld();
        UseSpots(world, 2);
        world.Template.Segments[0].Modulation = Modulation.Pulse(18, 50);
        Assert.Contains(world.BuildPlan().Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("shorter than one cycle"));

        world.Template.DwellSeconds = 0.06;
        var plan = world.BuildPlan();
        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));
        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(plan, new TestSession { Operator = "test" });
        Assert.Equal("completed", session.Outcome);
        var log = world.Bench.GetInstrument("gen").CommandLog;
        Assert.Contains(log, c => c.StartsWith("PULS:PER 0.0555"));
        Assert.Contains(log, c => c.StartsWith("PULS:WIDT 0.0277"));
        Assert.False(world.Bench.PulseOn);
    }

    // ── templates from the standards ────────────────────────────────────────────────────────

    [Fact]
    public void Every_preset_is_review_required_carries_its_source_and_can_run_its_own_signal()
    {
        Assert.NotEmpty(TemplatePresets.All);
        Assert.Equal(TemplatePresets.All.Count, TemplatePresets.All.Select(p => p.Id).Distinct().Count());
        foreach (var preset in TemplatePresets.All)
        {
            var t = TemplatePresets.Create(preset);
            Assert.True(t.ReviewRequired, preset.Id);
            Assert.NotEmpty(t.Source);
            Assert.NotEmpty(t.Segments);
            Assert.All(t.Segments, s =>
            {
                Assert.NotEmpty(s.Frequencies().PointsHz);           // runnable frequencies
                Assert.Empty(t.ModulationFor(s).Problems());          // a valid signal
                Assert.True(t.DwellSeconds >= t.ModulationFor(s).CycleSeconds, $"{preset.Id} {s.Name}: dwell under one cycle");
                Assert.True(string.IsNullOrEmpty(s.HardwareSetupId)); // the lab binds it
            });
            // a preset that names a basic standard obeys its rules
            var family = StandardRules.FamilyOf(t.Standard);
            if (StandardRules.MinDwellSeconds(family) is { } min) Assert.True(t.DwellSeconds >= min, preset.Id);
            Assert.All(t.Segments, s => Assert.Empty(StandardRules.OversizedSteps(family, s.Stepping, s.Frequencies().PointsHz)));
            // two presets never share one template object
            Assert.NotSame(t, TemplatePresets.Create(preset));
        }
    }

    [Fact]
    public void IEC_60601_1_2_Table_9_is_the_fifteen_frequencies_with_their_own_signal_and_level()
    {
        var t = TemplatePresets.Create(TemplatePresets.Find("iec-60601-1-2-table9")!);
        var rows = t.Segments.SelectMany(s => s.Frequencies().PointsHz.Select(hz => (Mhz: hz / 1e6, Level: s.TargetValue, Mod: t.ModulationFor(s)))).ToList();
        Assert.Equal(new double[] { 385, 450, 710, 745, 780, 810, 870, 930, 1720, 1845, 1970, 2450, 5240, 5500, 5785 }, rows.Select(r => r.Mhz));

        (double? Level, string Signal) At(double mhz)
        {
            var r = rows.Single(x => x.Mhz == mhz);
            return (r.Level, r.Mod.IsFm ? $"FM {r.Mod.DeviationHz} {r.Mod.RateHz}" : $"PM {1e6 / r.Mod.PulsePeriodUs:0} {r.Mod.PulseDutyCycle * 100:0}");
        }
        Assert.Equal((27, "PM 18 50"), At(385));
        Assert.Equal((28, "FM 5000 1000"), At(450));
        Assert.Equal((9, "PM 217 50"), At(745));
        Assert.Equal((28, "PM 18 50"), At(870));
        Assert.Equal((28, "PM 217 50"), At(1970));
        Assert.Equal((28, "PM 217 50"), At(2450));
        Assert.Equal((9, "PM 217 50"), At(5500));
    }

    [Fact]
    public void CISPR_35_and_IEC_60945_carry_their_own_numbers()
    {
        var c35 = TemplatePresets.Create(TemplatePresets.Find("cispr-35-table1")!);
        Assert.Equal(3, c35.TargetValue);
        Assert.Equal(new double[] { 1800, 2600, 3500, 5000 },
            c35.Segments.Where(s => s.Stepping == FrequencyStepping.List).SelectMany(s => s.SpotFrequenciesHz).Select(h => h / 1e6));

        // IEC 60945 10.4.2: 400 Hz AM, 10 V/m, and sweep rates of approximately 1.5e-3 decades/s to 1 GHz and 0.5e-3 above
        var m = TemplatePresets.Create(TemplatePresets.Find("iec-60945-10-4")!);
        Assert.Equal(400, m.Modulation.RateHz);
        Assert.Equal(10, m.TargetValue);
        double Rate(BandSegment s) => Math.Log10(1 + s.StepPercent / 100) / m.DwellSeconds;
        Assert.InRange(Rate(m.Segments[0]), 0, 1.5e-3);
        Assert.InRange(Rate(m.Segments[1]), 0, 0.5e-3);
        Assert.Equal(8, m.Positions.Count);
    }

    // ── the scope of accreditation (R-13) ───────────────────────────────────────────────────

    private static AccreditationScope ExampleScope() => new()
    {
        Body = "A2LA",
        Certificate = "1234.56",
        ValidUntil = new DateTime(2028, 5, 31),
        Methods =
        {
            new ScopeMethod { Method = "IEC 61000-4-3", Aliases = { "EN 61000-4-3", "EN IEC 61000-4-3" }, MinHz = 80e6, MaxHz = 6e9, MaxLevel = 10 },
            new ScopeMethod { Method = "ISO 11452-1", MinHz = 80e6, MaxHz = 6e9, MaxLevel = 10 }
        }
    };

    private static TestTemplate Iec(double level, double stopHz = 1e9) => new()
    {
        Name = "t", Standard = "IEC 61000-4-3", TargetValue = level,
        Segments = { new BandSegment { Name = "b", StartHz = 80e6, StopHz = stopHz, StepPercent = 1 } }
    };

    [Fact]
    public void A_run_on_the_scope_says_so_and_one_off_it_says_why()
    {
        var scope = ExampleScope();
        var now = new DateTimeOffset(2026, 9, 23, 12, 0, 0, TimeSpan.Zero);
        Assert.Empty(scope.Problems());

        var on = scope.Assess(Iec(3), now);
        Assert.True(on.Covered, on.Statement);
        Assert.StartsWith("Within the scope of accreditation A2LA 1234.56", on.Statement);
        Assert.True(scope.Assess(new TestTemplate { Standard = "EN IEC 61000-4-3:2020", TargetValue = 10,
            Segments = { new BandSegment { Name = "b", StartHz = 80e6, StopHz = 1e9 } } }, now).Covered);

        var iso2 = scope.Assess(new TestTemplate { Standard = "ISO 11452-2", TargetValue = 10,
            Segments = { new BandSegment { Name = "b", StartHz = 80e6, StopHz = 1e9 } } }, now);
        Assert.False(iso2.Covered);
        Assert.Contains("ISO 11452-2 is not on the scope", iso2.Statement);
        Assert.Contains("must not be reported as accredited", iso2.Statement);

        Assert.Contains("above the scope's 10 V/m", scope.Assess(Iec(28), now).Statement);
        Assert.Contains("outside 80 MHz to 6 GHz", scope.Assess(Iec(3, 18e9), now).Statement);
        Assert.Contains("expired on 2028-05-31", scope.Assess(Iec(3), new DateTimeOffset(2028, 6, 1, 0, 0, 0, TimeSpan.Zero)).Statement);

        // a product standard is covered only if the scope lists it
        var t9 = TemplatePresets.Create(TemplatePresets.Find("iec-60601-1-2-table9")!);
        Assert.False(scope.Assess(t9, now).Covered);
        scope.Methods.Add(new ScopeMethod { Method = "IEC 60601-1-2", MinHz = 80e6, MaxHz = 6e9, MaxLevel = 28 });
        Assert.True(scope.Assess(t9, now).Covered, scope.Assess(t9, now).Statement);
    }

    [Fact]
    public void A_typed_spot_list_takes_commas_spaces_and_lines_and_names_a_bad_entry()
    {
        Assert.True(FrequencyList.TryParseMhzList("385, 450;710\n745 780", out var hz, out _));
        Assert.Equal(new[] { 385e6, 450e6, 710e6, 745e6, 780e6 }, hz);
        Assert.False(FrequencyList.TryParseMhzList("385, 4,50x", out hz, out var error));
        Assert.Empty(hz);
        Assert.Contains("'50x'", error);
        Assert.False(FrequencyList.TryParseMhzList("385 -1", out _, out error));
        Assert.Contains("'-1'", error);
    }

    [Theory]
    [InlineData(4, 4, 50, true)]   // the classic 1.5 m × 1.5 m, 16 points
    [InlineData(3, 4, 50, true)]   // any shape of 0.5 m squares
    [InlineData(2, 2, 50, false)]  // the centre point is necessary for the minimum square: the 5-point method
    [InlineData(4, 4, 15, false)]  // the lab's old 4 × 4 at 15 cm: a lab rule
    [InlineData(1, 5, 50, false)]  // a line is not an area
    public void Only_a_grid_of_half_metre_squares_is_an_IEC_area(int rows, int cols, double cm, bool iec)
    {
        Assert.Equal(iec, UniformFieldGeometry.IsIecArea(rows, cols, cm));
        if (!iec) Assert.StartsWith("Lab rule", UniformFieldGeometry.WhyNotIec(rows, cols, cm));
    }

    [Fact]
    public void The_report_states_the_scope_the_source_and_each_band_s_frequencies()
    {
        var world = new TestWorld();
        UseSpots(world, 1, 3);
        world.Template.Source = "Lab test plan TP-12 rev 3, clause 4";
        var plan = world.BuildPlan();
        var session = new TestSession
        {
            Operator = "test", Outcome = "completed",
            ScopeStatement = ExampleScope().Assess(world.Template, DateTimeOffset.UtcNow).Statement
        };
        var html = SessionReport.Html(session, plan.Snapshot);
        Assert.Contains("Accreditation", html);
        Assert.Contains("NOT covered by the laboratory&#39;s accreditation", html); // a simulation is on no scope
        Assert.Contains("Lab test plan TP-12 rev 3, clause 4", html);
        Assert.Contains("2 spot frequencies: 84, 92.61 MHz", html);
    }

    [Fact]
    public void An_unreadable_scope_file_is_reported_not_taken_as_a_scope()
    {
        var dir = Directory.CreateTempSubdirectory("caffeinated-scope").FullName;
        try
        {
            var data = new CaffeinatedDataLayout(dir); // never Resolve: CAFFEINATED_DATA would point it at a real lab folder
            var t = new TestWorld().Template;
            Assert.Same(ScopeAssessment.NotConfigured, ScopeStore.Assess(data, t, DateTimeOffset.UtcNow));
            File.WriteAllText(ScopeStore.PathIn(data), "{ not json");
            var a = ScopeStore.Assess(data, t, DateTimeOffset.UtcNow);
            Assert.False(a.Covered);
            Assert.Contains("cannot be read", a.Statement);
            Assert.Contains("makes no statement about accreditation", a.Statement);

            // the shipped example loads and is usable as a starting point
            var example = Path.Combine(AppContext.BaseDirectory, "scope", "example.scope.json");
            if (File.Exists(example))
                Assert.Contains("shipped example", Assert.Single(JsonStore.Load<AccreditationScope>(example).Problems())); // usable after the lab enters its body and certificate
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_broken_or_missing_scope_makes_no_claim_either_way()
    {
        var broken = new AccreditationScope { Body = "A2LA" };
        var a = broken.Assess(Iec(3), DateTimeOffset.UtcNow);
        Assert.False(a.Covered);
        Assert.Contains("makes no statement about accreditation", a.Statement);
        Assert.Contains("makes no statement about accreditation", ScopeAssessment.NotConfigured.Statement);
    }
}
