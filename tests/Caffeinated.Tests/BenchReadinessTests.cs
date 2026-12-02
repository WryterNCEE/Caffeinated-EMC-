using System.Text;
using Caffeinated.Core;
using Caffeinated.Data.Emc32Import;
using Caffeinated.Drivers;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// All the items found during the preparation for the first real-RF bench visit (2026-09-21).
/// The virtual bench showed none of them, and each of them is important on the rack: swapped
/// polarizations on import, no level scaling, limits from the incorrect amplifier, no
/// forward-power trip, multi-band templates that ran on the corrections of one band, and
/// forward power verified with modulation on.
/// </summary>
public class BenchReadinessTests
{
    // ── importer: polarization comes from the file, not from convention ───────

    private static string CalFile(string nameRow, params string[] rows) =>
        "[FileInfo]\r\nMeasClass=1 EMS radiated\r\n\r\n[TableHeader]\r\n" + nameRow + "\r\n\r\n[TableValues]\r\n" +
        string.Join("\r\n", rows) + "\r\n";

    private static List<CalTable> ImportCal(string content)
    {
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-bench", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "Live.ReferenceCalib");
            File.WriteAllText(path, content, Encoding.Unicode);
            return Emc32Importer.ImportCalTables(path);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void H_first_cal_files_import_with_the_right_polarization()
    {
        // the layout of 1666 of the 1759 cal files in a live lab dump — H columns FIRST
        var tables = ImportCal(CalFile(
            "Name=\tFrequency\tGenerator Level/H\tTransducer Level/H\tImmunity Level/H\tGenerator Level/V\tTransducer Level/V\tImmunity Level/V",
            "80.0E+0\t13.0E+0\t67.0E+0\t10.0E+0\t-9.5E+0\t31.8E+0\t10.0E+0"));

        var v = tables.Single(t => t.Name == "Live");
        var h = tables.Single(t => t.Name == "Live (H)");
        Assert.Equal(-9.5, v.Points[0].GeneratorLevelDbm, 6); // V really is V
        Assert.Equal(31.8, v.Points[0].ForwardPowerW, 6);
        Assert.Equal(13.0, h.Points[0].GeneratorLevelDbm, 6); // and the hot H column stays in "(H)"
        Assert.Equal(10.0, v.CalLevel);
        Assert.Equal(10.0, h.CalLevel);
        Assert.Equal("Live", tables[0].Name); // base table first
    }

    [Fact]
    public void Unlabelled_and_headerless_cals_import_as_one_table_never_a_guessed_pair()
    {
        var conducted = ImportCal(CalFile(
            "Name=\tFrequency\tGenerator Level\tTransducer Level\tImmunity Level",
            "0.15E+0\t-20.0E+0\t1.0E+0\t3.0E+0")).Single();
        Assert.Equal("Live", conducted.Name);
        Assert.Equal(3.0, conducted.CalLevel);

        var headerless = ImportCal("[FileInfo]\r\nMeasClass=1\r\n\r\n[TableValues]\r\n80.0E+0\t-5.0E+0\t99.0E+0\t10.0E+0\r\n").Single();
        Assert.Equal(-5.0, headerless.Points[0].GeneratorLevelDbm, 6);
    }

    [Fact]
    public void A_cal_recorded_at_mixed_levels_has_no_single_cal_level()
    {
        var table = ImportCal(CalFile(
            "Name=\tFrequency\tGenerator Level\tTransducer Level\tImmunity Level",
            "80.0E+0\t-10.0E+0\t30.0E+0\t10.0E+0",
            "90.0E+0\t-10.0E+0\t30.0E+0\t3.0E+0")).Single();
        Assert.Null(table.CalLevel); // the program cannot scale it as one table — the level stays unknown, and the program never calculates an average
    }

    [Fact]
    public void A_template_keeps_each_bands_own_level_and_the_cal_table_it_names()
    {
        const string template =
            "[FileInfo]\r\nMeasClass=1 EMS radiated\r\n\r\n" +
            "[Immunity]\r\nLevelUnit=V/m\r\nHWSetup=EMS radiated\\Bench\r\nSubrangesNo= 2\r\nRCTable=Some Folder\\Live\r\n\r\n" +
            "[Subrange1]\r\nStartFrq=80.0E+6\r\nStopFrq=1.0E+9\r\nStepSize=1.0E+0\r\nImmunityLevel=3.0E+0\r\nDwellTime=2.0E+0\r\n\r\n" +
            "[Subrange2]\r\nStartFrq=1.4E+9\r\nStopFrq=2.0E+9\r\nStepSize=1.0E+0\r\nImmunityLevel=1.0E+0\r\nDwellTime=2.0E+0\r\n";
        var cal = CalFile(
            "Name=\tFrequency\tGenerator Level/H\tTransducer Level/H\tImmunity Level/H\tGenerator Level/V\tTransducer Level/V\tImmunity Level/V",
            "80.0E+0\t-6.0E+0\t38.0E+0\t10.0E+0\t-9.5E+0\t31.8E+0\t10.0E+0");

        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-bench", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Workhorse.EMSConfiguration"), template, Encoding.Unicode);
            File.WriteAllText(Path.Combine(dir, "Live.ReferenceCalib"), cal, Encoding.Unicode);
            var result = Emc32Importer.ImportFolder(dir);

            var t = result.Templates.Single();
            Assert.True(t.ReviewRequired); // a bound cal table never removes the human review
            Assert.Equal(3.0, t.TargetValue);
            Assert.Null(t.Segments[0].TargetValue);         // the same as the level of the template
            Assert.Equal(1.0, t.Segments[1].TargetValue);   // this band runs at its own level
            Assert.All(t.Segments, s => { Assert.Equal("Live", s.CalTableName); Assert.Equal("Live (H)", s.CalTableNameH); });
            Assert.Contains(result.Log, l => l.Contains("3 / 1"));
            Assert.Contains(result.Log, l => l.Contains("VERIFY during review"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_bands_own_level_drives_its_scaling()
    {
        var world = new TestWorld();
        world.Template.TargetValue = 10.0;
        world.Template.Segments[0].TargetValue = 1.0; // −20 dB compared with the 10 V/m cal

        var plan = world.BuildPlan();

        Assert.All(plan.Points, p => Assert.Equal(world.GenLevelDbm - 20.0, p.GeneratorLevelDbm, 6));
        Assert.Contains(plan.Issues, i => i.Message.Contains("test level 1: the run uses cal table"));
    }

    [Fact]
    public void An_emc32_frequency_grid_matches_the_plan_grid_point_for_point()
    {
        // EMC32 rounds every 1 % step to ~10 significant digits and calculates the next step from the ROUNDED
        // value; Caffeinated EMC multiplies exactly. The drift of a real lab cal is more than 1e-9 at the 50th
        // point. Before the fix, that made it impossible to play back every real cal table above 131 MHz.
        var emc32 = new List<double>();
        for (var f = 80.0; f < 1000.0; f = double.Parse((f * 1.01).ToString("G10"))) emc32.Add(f * 1e6);
        emc32.Add(1000e6);

        var cal = new CalTable { Name = "EMC32-grid", Points = emc32.Select(hz => new CalPoint(hz, -10, 30, 0)).ToList() };
        var plan = FrequencyList.LogSteps("plan", 80e6, 1000e6, 1);

        Assert.Equal(emc32.Count, plan.PointsHz.Count);
        Assert.Contains(plan.PointsHz.Zip(emc32), p => Math.Abs(p.First - p.Second) / p.First > 1e-9); // the drift is real
        foreach (var hz in plan.PointsHz)
            Assert.Equal(-10, cal.PointAt(hz, allowInterpolation: false).GeneratorLevelDbm); // …and harmless

        // the tolerance can never connect two real points: adjacent points are 1 % apart
        Assert.Throws<TableRangeException>(() => cal.PointAt(80.4e6, allowInterpolation: false));
    }

    // ── plan: level scaling, drive ceiling, honest warnings ───────────────────

    [Fact]
    public void A_test_below_the_cal_level_is_scaled_down_in_drive_and_in_expected_power()
    {
        var world = new TestWorld();
        world.Template.TargetValue = 3.0; // compared with the 18 V/m level setting

        var plan = world.BuildPlan();

        Assert.True(plan.IsRunnable);
        var offsetDb = 20.0 * Math.Log10(3.0 / 10.0); // −10.46 dB below the 10 V/m drive, −15.56 dB below the cal's
        Assert.All(plan.Points, p =>
        {
            Assert.Equal(world.GenLevelDbm + offsetDb, p.GeneratorLevelDbm, 6);
            Assert.Equal(world.TargetForwardW * 0.09, p.ExpectedForwardW, 6); // power changes with the square
        });
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Info && i.Message.Contains("scaled by -15.56 dB"));
    }

    [Fact]
    public void A_test_above_the_cal_level_is_refused()
    {
        var world = new TestWorld();
        world.Template.TargetValue = 20.0; // more than the 18 V/m at which the table was set

        var plan = world.BuildPlan();

        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("scaling up"));
        Assert.Empty(plan.Points);
    }

    [Fact]
    public void A_cal_without_a_recorded_level_plays_back_unscaled_and_says_so()
    {
        var world = new TestWorld();
        world.Cal.CalLevel = null;
        world.Template.TargetValue = 3.0;
        world.Template.Modulation = Modulation.Cw(); // with the carrier-held AM the unknown E_L is refused (S-4)

        var plan = world.BuildPlan();

        Assert.All(plan.Points, p => Assert.Equal(world.GenLevelDbm + TestWorld.LevelFactorDb, p.GeneratorLevelDbm, 6)); // as recorded
        Assert.Contains(plan.Issues, i => i.Message.Contains("does not record the level"));

        world.Template.Modulation = Modulation.Iec61000_4_3();
        Assert.Contains(world.BuildPlan().Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("does not record the level it was set at"));
    }

    [Fact]
    public void Drive_above_the_generator_ceiling_is_a_plan_error_before_any_rf()
    {
        var world = new TestWorld();
        // two compressed points, the same as in the live 2015 H-pol cal at 88–110 MHz (+13 dBm recorded)
        // (the table was set at 18 V/m and plays back 5.1 dB lower: 17.00 and 16.20 dBm at the test level)
        world.Cal.Points[1] = world.Cal.Points[1] with { GeneratorLevelDbm = 17.0 + TestWorld.LevelFactorDb };
        world.Cal.Points[2] = world.Cal.Points[2] with { GeneratorLevelDbm = 16.2 + TestWorld.LevelFactorDb };

        var plan = world.BuildPlan(); // the generator ceiling is 15 dBm

        Assert.False(plan.IsRunnable);
        var error = Assert.Single(plan.Issues, i => i.Severity == IssueSeverity.Error);
        Assert.Contains("2 point(s)", error.Message);
        Assert.Contains("17.00 dBm", error.Message);
    }

    [Fact]
    public void Carrier_held_AM_at_the_level_setting_is_one_readable_error_not_one_per_point()
    {
        // an imported EMC32 table made at the test level: E_T = E_L, and the AM peak is 5.1 dB above every calibrated level
        var world = new TestWorld(calHeadroomDb: 0);
        world.Cal.CalLevel = 10.0;
        world.Cal.Points = world.Cal.Points
            .Select(p => p with { GeneratorLevelDbm = p.GeneratorLevelDbm - TestWorld.LevelFactorDb, ForwardPowerW = p.ForwardPowerW / 3.24 })
            .ToList();

        var errors = world.BuildPlan().Issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
        var error = Assert.Single(errors);
        Assert.Contains("E_T shall not exceed E_L / 1.8", error.Message);

        // a test at E_L / 1,8 or lower is the method: 5.55 V/m on the 10 V/m table runs
        world.Template.TargetValue = 10.0 / 1.8;
        Assert.True(world.BuildPlan().IsRunnable);
    }

    [Fact]
    public void A_position_listed_twice_is_called_out()
    {
        // the seeded SIM template had "Face 1 / V" twice (a bare collection initializer
        // appends to the default). Every demo run did the sweep twice and gave no message
        Assert.Single(new TestTemplate().Positions);

        var world = new TestWorld();
        world.Template.Positions = new List<string> { "Face 1 / V", "face 1 / v " };

        var plan = world.BuildPlan();
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("is in the list 2 times"));
    }

    [Fact]
    public void A_physical_setup_is_warned_about_every_blind_spot()
    {
        var world = new TestWorld();
        world.GenProfile.Mode = DeviceMode.Physical;
        world.Setup.Elements.RemoveAll(e => e.Role == PathRole.Amplifier); // imported setups have this form
        world.Setup.ForwardCorrectionDb = 60;                              // …with only the forward path wired

        var warnings = world.BuildPlan().Issues.Where(i => i.Severity == IssueSeverity.Warning).Select(i => i.Message).ToList();
        Assert.Contains(warnings, m => m.Contains("no amplifier profile is bound"));
        Assert.Contains(warnings, m => m.Contains("reflected channel has none"));

        world.Setup.ReflectedChannel = 0;
        warnings = world.BuildPlan().Issues.Select(i => i.Message).ToList();
        Assert.Contains(warnings, m => m.Contains("reflected power is NOT monitored"));
        Assert.DoesNotContain(warnings, m => m.Contains("reflected channel has none"));
    }

    [Fact]
    public void Segments_on_different_generators_cannot_share_one_run()
    {
        var world = new TestWorld();
        var other = new HardwareSetup { Name = "OTHER", GeneratorProfileId = "another-gen", PowerMeterProfileId = world.MeterProfile.Id };
        world.Template.Segments.Add(new BandSegment
        {
            Name = "seg-2", StartHz = 80e6, StopHz = 100e6, StepPercent = 5,
            HardwareSetupId = other.Id, CalTableName = "SIM-CAL"
        });
        var setups = world.Setups;
        setups[other.Id] = other;

        var plan = SweepPlanBuilder.Build(world.Template, setups, world.Cals, world.Profiles);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("different generators or power meters"));
    }

    // ── watchdog + limits ─────────────────────────────────────────────────────

    [Fact]
    public void Watchdog_trips_on_forward_power_above_the_amplifier_rating()
    {
        var dog = new Watchdog(maxReflectedW: 25, maxForwardW: 150);
        dog.Feed(149, 1);
        Assert.Equal(TripLevel.None, dog.State);
        dog.Feed(151, 1);
        Assert.Equal(TripLevel.RfOff, dog.State);
        Assert.Contains("amplifier rating", dog.TripReason);
    }

    [Fact]
    public void Watchdog_trips_when_forward_power_is_far_above_the_cal_expectation()
    {
        var dog = new Watchdog(maxReflectedW: 25, maxForwardW: 150);
        dog.FeedAgainstExpectation(forwardW: 39, reflectedW: 1, expectedForwardW: 30); // +1.1 dB: a drift
        Assert.Equal(TripLevel.None, dog.State);
        dog.FeedAgainstExpectation(forwardW: 70, reflectedW: 1, expectedForwardW: 30); // +3.7 dB: an over-field
        Assert.Equal(TripLevel.RfOff, dog.State);
        Assert.Contains("above the", dog.TripReason);
    }

    [Fact]
    public void Watchdog_limits_can_be_replaced_but_never_removed()
    {
        var dog = new Watchdog(25, 150);
        dog.SetLimits(10, 30);
        Assert.Equal(10, dog.MaxReflectedW);
        Assert.Equal(30, dog.MaxForwardW);
        Assert.Throws<ArgumentOutOfRangeException>(() => dog.SetLimits(0, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => dog.SetLimits(10, -1));
    }

    [Fact]
    public void Limits_come_from_the_amplifier_in_the_path_not_any_amplifier_in_the_store()
    {
        var world = new TestWorld(ampMaxForwardW: 150);
        world.AmpProfile.Limits.MaxReflectedPowerW = 40;
        // a second amplifier in the store with very different numbers (SIM amp beside the real one)
        var stray = new DeviceProfile
        {
            Name = "AAA-first-alphabetically", Class = DeviceClass.Amplifier,
            Limits = new SafetyLimits { MaxForwardPowerW = 5000, MaxReflectedPowerW = 900 }
        };
        var profiles = new Dictionary<string, DeviceProfile> { [stray.Id] = stray };
        foreach (var (k, v) in world.Profiles) profiles[k] = v;

        var ctx = SetupContext.Resolve(world.Setup, profiles, null);

        Assert.Equal(40, ctx.MaxReflectedW);
        Assert.Equal(150, ctx.MaxForwardW); // the 1000 W coupler rating does not make it tighter
        Assert.Contains("SIM-AMP-150W", ctx.LimitsSource);

        world.Setup.Elements.First(e => e.Role == PathRole.Coupler).MaxPowerW = 100;
        Assert.Equal(100, SetupContext.Resolve(world.Setup, profiles, null).MaxForwardW); // the weakest element sets the limit

        world.Setup.Elements.RemoveAll(e => e.Role == PathRole.Amplifier);
        world.Setup.Elements.ForEach(e => e.MaxPowerW = null);
        var unbound = SetupContext.Resolve(world.Setup, profiles, null);
        Assert.Equal(SetupContext.DefaultMaxReflectedW, unbound.MaxReflectedW);
        Assert.Null(unbound.MaxForwardW);
    }

    // ── runner ────────────────────────────────────────────────────────────────

    private static PlaybackRunner Runner(TestWorld world, Watchdog? dog = null, PlaybackOptions? options = null) =>
        new(world.NewGenerator(), world.NewMeter(), world.Setup, dog ?? new Watchdog(20), options);

    [Fact]
    public async Task Forward_power_is_verified_unmodulated_then_the_dwell_is_modulated()
    {
        var world = new TestWorld(); // template: 80 % AM — the virtual meter reads that +1.2 dB high
        var gen = world.Bench.GetInstrument("gen");

        var session = await Runner(world).RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.All(session.Points, p =>
        {
            Assert.Equal(PointVerdict.Pass, p.Verdict);
            Assert.Equal(world.TargetForwardW, p.MeasuredForwardW, 2); // the CW reading, comparable with the cal
        });

        // per point: modulation OFF → set → RF ON → (verify) → modulation ON
        var log = gen.CommandLog;
        var firstOff = log.IndexOf("AM:STAT OFF");
        var firstRfOn = log.IndexOf("OUTP ON");
        var firstOn = log.FindIndex(firstRfOn, c => c == "AM:STAT ON");
        Assert.True(firstOff >= 0 && firstOff < firstRfOn && firstRfOn < firstOn);
        Assert.Equal(session.Points.Count, log.Count(c => c == "AM:STAT ON")); // arming leaves it OFF

        Assert.False(world.Bench.AmOn);  // the run left the generator in a safe state
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task An_amplifier_left_hotter_than_on_cal_day_halts_the_run()
    {
        var world = new TestWorld();
        world.Bench.AmpGainDb += 5; // the gain knob is not in the position that it had during calibration

        var session = await Runner(world, new Watchdog(20, maxForwardW: 500))
            .RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("halted-by-watchdog", session.Outcome);
        Assert.Contains(session.Events, e => e.Type == "watchdog.RfOff" && e.Detail.Contains("dB above"));
        Assert.Equal(PointVerdict.Inconclusive, Assert.Single(session.Points).Verdict);
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task A_template_crossing_an_amplifier_boundary_switches_corrections_and_limits_per_band()
    {
        var world = new TestWorld();

        // band 2: its own setup with a 3 dB meter-path correction and a smaller amplifier
        var smallAmp = new DeviceProfile
        {
            Name = "SIM-AMP-SMALL", Class = DeviceClass.Amplifier,
            Limits = new SafetyLimits { MaxForwardPowerW = 900, MaxReflectedPowerW = 12 }
        };
        var band2 = new HardwareSetup
        {
            Name = "SIM-BAND-2",
            GeneratorProfileId = world.GenProfile.Id, PowerMeterProfileId = world.MeterProfile.Id,
            ForwardCorrectionDb = 3.0, ReflectedCorrectionDb = 3.0,
            Elements = { new PathElement { Name = "SIM-AMP-SMALL", Role = PathRole.Amplifier, DeviceProfileId = smallAmp.Id } }
        };
        var factor = Math.Pow(10, 0.3);
        var cal2 = new CalTable
        {
            Name = "SIM-CAL-2", CalLevel = TestWorld.CalLevelVm, SetupHash = band2.ContentHash(), PerformedAt = DateTimeOffset.UtcNow,
            // correct ONLY if the runner applies the +3 dB correction of band 2 to the readings of band 2
            Points = world.Cal.Points.Select(p => p with { ForwardPowerW = p.ForwardPowerW * factor }).ToList()
        };
        world.Template.Segments.Add(new BandSegment
        {
            Name = "seg-band-2", StartHz = 80e6, StopHz = 100e6, StepPercent = 5,
            HardwareSetupId = band2.Id, CalTableName = cal2.Name
        });

        var setups = world.Setups; setups[band2.Id] = band2;
        var cals = world.Cals; cals[cal2.Name] = cal2;
        var profiles = world.Profiles; profiles[smallAmp.Id] = smallAmp;
        world.AmpProfile.Limits.MaxReflectedPowerW = 30;

        var plan = SweepPlanBuilder.Build(world.Template, setups, cals, profiles);
        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));

        var contexts = new[] { world.Setup, band2 }.ToDictionary(s => s.Id, s => SetupContext.Resolve(s, profiles, null));
        var prompts = new List<string>();
        var dog = contexts[world.Setup.Id].NewWatchdog();
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, dog, new PlaybackOptions
        {
            SetupContexts = contexts,
            OperatorPrompt = p => { prompts.Add(p); return Task.CompletedTask; }
        }, contexts[world.Setup.Id].Corrections);

        var session = await runner.RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict)); // band 2 read with ITS correction
        Assert.Equal(2, session.Events.Count(e => e.Type == "segment.setup"));
        Assert.Equal(12, dog.MaxReflectedW);                                          // the amplifier of band 2 now sets the limits
        Assert.Equal(900, dog.MaxForwardW);
        Assert.DoesNotContain("HARDWARE CHANGE", prompts[0]);
        Assert.Contains("HARDWARE CHANGE", prompts[1]);
        Assert.Contains("SIM-BAND-2", prompts[1]);
    }

    [Fact]
    public async Task A_path_without_a_reflected_sensor_never_queries_one()
    {
        var world = new TestWorld();
        world.Setup.ReflectedChannel = 0;
        world.Cal.SetupHash = world.Setup.ContentHash();

        var session = await Runner(world).RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.DoesNotContain("SENS2:DATA?", world.Bench.GetInstrument("meter").CommandLog);
        Assert.Contains(session.Events, e => e.Type == "reflected.unmonitored");
        Assert.All(session.Points, p => Assert.Equal(0, p.ReflectedW));
    }

    [Fact]
    public async Task Stepping_down_in_level_drops_the_level_before_moving_frequency()
    {
        var world = new TestWorld();
        world.Template.Modulation.Enabled = false;
        // for the second point, 6 dB less drive is necessary than for the first
        world.Cal.Points[1] = world.Cal.Points[1] with
        {
            GeneratorLevelDbm = world.GenLevelDbm - 6,
            ForwardPowerW = world.TargetForwardW / Math.Pow(10, 0.6)
        };
        var gen = world.Bench.GetInstrument("gen");

        var session = await Runner(world).RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });
        Assert.Equal("completed", session.Outcome);

        // from the first point: the start-up park at −60 dBm (E-14) comes before it
        Assert.Equal("POW -60", gen.CommandLog.First(c => c.StartsWith("POW ")));
        var sets = gen.CommandLog.SkipWhile(c => !c.StartsWith("FREQ ")).Where(c => c.StartsWith("FREQ ") || c.StartsWith("POW ")).ToList();
        Assert.StartsWith("FREQ ", sets[0]); // first point: frequency, then level
        Assert.StartsWith("POW ", sets[1]);
        Assert.StartsWith("POW ", sets[2]);  // a step DOWN: level first…
        Assert.StartsWith("FREQ ", sets[3]); // …then the move
        Assert.StartsWith("FREQ ", sets[4]); // a step back up: move first
    }

    // ── calibration ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Calibration_forces_cw_and_sets_a_level_before_it_keys_rf()
    {
        var world = new TestWorld();
        var gen = world.Bench.GetInstrument("gen");
        gen.Handle("POW 10");        // the state that EMC32 (or a front-panel user) left
        gen.Handle("AM:STAT ON");
        gen.CommandLog.Clear();

        var runner = new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(), world.Setup, maxDriveDbm: 15);
        var result = await runner.RunAsync(FrequencyList.LogSteps("cal", 80e6, 100e6, 5), 10.0, "X", "000003");

        Assert.True(result.Complete, string.Join("; ", result.Issues));
        Assert.Equal(10.0, result.Table.CalLevel);
        var log = gen.CommandLog;
        Assert.True(log.IndexOf("AM:STAT OFF") >= 0 && log.IndexOf("AM:STAT OFF") < log.IndexOf("OUTP ON"));
        Assert.True(log.FindIndex(c => c.StartsWith("POW ")) < log.IndexOf("OUTP ON"), "RF was keyed at an inherited level");
        Assert.False(world.Bench.AmOn);
    }

    [Fact]
    public async Task A_probe_reading_low_cannot_walk_the_amplifier_past_its_rating()
    {
        var world = new TestWorld();
        world.Bench.FieldKPerSqrtW = 0.09; // the probe reads a tenth of the field: incorrect position, incorrect axis, discharged battery
        var events = new List<string>();

        var runner = new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(), world.Setup,
            maxDriveDbm: 15, new CalibrationOptions { EventSink = (t, _) => events.Add(t) },
            watchdog: new Watchdog(maxReflectedW: 50, maxForwardW: 150));
        var result = await runner.RunAsync(FrequencyList.LogSteps("cal", 80e6, 100e6, 5), 10.0, "X", "000003");

        Assert.True(result.Halted);
        Assert.Contains("amplifier rating", result.HaltReason);
        Assert.Empty(result.Table.Points);
        Assert.Contains("cal.halted", events);
        Assert.Contains("rf.off", events);
        Assert.False(world.Bench.RfOn);
        Assert.True(world.Bench.LevelDbm < 15, "the loop reached the drive ceiling before anything stopped it");
    }

    [Fact]
    public void Leveling_guard_stops_the_loop_and_says_it_was_not_a_convergence_failure()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        using var probe = world.NewProbe();
        gen.Connect(); probe.Connect();
        gen.SetRf(true);

        var steps = 0;
        var loop = new LevelingLoop(gen, probe.ReadVm, LeveledKind.FieldStrength, maxDriveDbm: 15) { Guard = () => ++steps < 3 };
        var result = loop.Run(target: 10.0, startLevelDbm: -30);

        Assert.True(result.Aborted);
        Assert.False(result.Converged);
        Assert.Equal(3, result.Iterations);
    }
}
