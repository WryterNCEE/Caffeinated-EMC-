using Caffeinated.App;
using Caffeinated.Core;

namespace Caffeinated.App.Tests;

/// <summary>The model of the emissions template editor: what it reads back, what it refuses, and what it offers.</summary>
public sealed class EmissionsTemplateEditorTests
{
    private static readonly Dictionary<string, EmissionsFactor> Factors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Bilog (H)"] = Flat("Bilog (H)", EmissionsFactorKind.AntennaFactor),
        ["Bilog (V)"] = Flat("Bilog (V)", EmissionsFactorKind.AntennaFactor),
        ["Cable"] = Flat("Cable", EmissionsFactorKind.CableLoss),
        ["Preamp"] = Flat("Preamp", EmissionsFactorKind.PreampGain),
    };

    private static readonly Dictionary<string, LimitLine> Limits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Class B"] = new LimitLine { Name = "Class B", Points = { new(30e6, 40), new(1e9, 54) } },
    };

    private static EmissionsFactor Flat(string name, EmissionsFactorKind kind) => new()
    {
        Name = name, Kind = kind, Points = { new CorrectionPoint(20e6, 10), new CorrectionPoint(1.1e9, 10) }
    };

    private static EmissionsTemplate Template() => new()
    {
        Name = "Lab", Standard = "FCC 15 B",
        Bands =
        {
            new EmissionsBand
            {
                Name = "30-1000", StartHz = 30e6, StopHz = 1e9, RbwHz = 120e3, StepHz = 60e3, DwellS = 0.001, AttenuationDb = 10,
                AntennaFactor = "Bilog", Factors = { "Cable", "Preamp" }, ScanLimitName = "Class B",
                Finals = { new EmissionsFinal { Detector = EmissionsDetector.QuasiPeak, LimitName = "Class B", DwellS = 1 } }
            }
        }
    };

    [Fact]
    public void A_template_comes_back_unchanged_and_shows_its_numbers_in_the_units_a_standard_uses()
    {
        var t = Template();
        var vm = new EmissionsTemplateEditorViewModel(t, Factors, Limits);
        var b = vm.Bands.Single();
        Assert.Equal(("30", "1000", "120", "60", "1", "10"), (b.StartMhz, b.StopMhz, b.RbwKhz, b.StepKhz, b.DwellMs, b.AttenuationDb));
        Assert.False(vm.IsDirty);
        Assert.True(vm.CanSave);
        Assert.Empty(vm.Problems);

        var back = vm.Edited();
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(t), System.Text.Json.JsonSerializer.Serialize(back));
    }

    [Fact]
    public void A_value_that_is_not_a_number_is_named_and_blocks_the_save_and_a_comma_decimal_is_read()
    {
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits);
        var b = vm.Bands.Single();
        b.StepKhz = "6o";
        Assert.False(vm.CanSave);
        Assert.Contains(vm.Problems, p => p.Contains("step (kHz) '6o' is not a number"));
        Assert.True(vm.IsDirty);

        b.StepKhz = "40";
        b.DwellMs = "1,5";
        Assert.True(vm.CanSave);
        Assert.Equal(0.0015, vm.Edited().Bands[0].DwellS, 9);
    }

    [Fact]
    public void A_missing_table_is_a_plan_problem_that_still_saves_and_a_taken_name_does_not()
    {
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits, new[] { "Other" });
        vm.Bands[0].ScanLimit = "Class A";
        Assert.True(vm.CanSave);
        Assert.Contains(vm.PlanProblems, p => p.Contains("'Class A' is not in CaffeinatedData"));
        Assert.Contains("a run would refuse it", vm.Verdict);

        vm.Name = "other ";
        Assert.False(vm.CanSave);
        Assert.Contains(vm.Problems, p => p.Contains("already called 'other'"));
    }

    [Fact]
    public void Per_polarisation_antenna_factors_are_offered_once_and_losses_and_gains_apart_from_them()
    {
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits);
        Assert.Equal(new[] { "Bilog" }, vm.AntennaFactorNames);
        Assert.Equal(new[] { "Cable", "Preamp" }, vm.OtherFactorNames);
        Assert.Equal(new[] { "Class B" }, vm.LimitNames);
    }

    [Fact]
    public void The_mast_and_turntable_are_chosen_by_the_stations_names_and_one_it_lacks_is_warned_not_refused()
    {
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits)
        {
            MastNames = new[] { "3 m", "10 m" }, TurntableNames = new[] { "Turntable" },
        };
        vm.Mast = "10 m";
        vm.Turntable = "Turntable";
        Assert.DoesNotContain(vm.Warnings, w => w.Contains("this station has no"));
        Assert.Equal(("10 m", "Turntable"), (vm.Edited().Mast, vm.Edited().Turntable));

        // a template made at another station can refer to a mast that this station does not have: the editor says so, and it still saves
        vm.Mast = "5 m";
        Assert.Contains(vm.Warnings, w => w.Contains("this station has no mast named '5 m'") && w.Contains("'3 m', '10 m'"));
        Assert.True(vm.CanSave);

        // the new options come back as edited
        var b = vm.Bands[0];
        b.RecentreFinals = false;
        b.LongDwellWithinDb = "2";
        b.LongDwellS = "20";
        b.UncertaintyDb = "5,2";
        vm.MaximiseEachFinal = false;
        var band = vm.Edited().Bands[0];
        Assert.Equal((false, 2.0, 20.0, (double?)5.2), (band.RecentreFinals, band.LongDwellWithinDb, band.LongDwellS, band.UncertaintyDb));
        Assert.False(vm.Edited().MaximiseEachFinal);
        // the finals of an analyzer band: the zoom span (empty = twice the RBW) and the preselector switch (2026-10-23)
        Assert.Equal((0.0, true), (band.FinalSpanHz, band.CentrePreselector));
        b.FinalSpanKhz = "500";
        b.CentrePreselector = false;
        Assert.Equal((500e3, false), (vm.Edited().Bands[0].FinalSpanHz, vm.Edited().Bands[0].CentrePreselector));
        b.FinalSpanKhz = "-1";
        Assert.False(vm.CanSave);
        b.FinalSpanKhz = "";
        Assert.Equal(0, vm.Edited().Bands[0].FinalSpanHz);
        // the RF input of the band (2026-10-24): Input 1 if the box is not ticked
        Assert.Equal(1, vm.Edited().Bands[0].RfInput);
        b.RfInputTwo = true;
        Assert.Equal(2, vm.Edited().Bands[0].RfInput);
        b.UncertaintyDb = "";
        Assert.Null(vm.Edited().Bands[0].UncertaintyDb);
        b.UncertaintyDb = "0";
        Assert.False(vm.CanSave);
    }

    [Fact]
    public void A_band_added_above_1_GHz_takes_the_preset_settings_the_chain_of_the_selected_band_and_peak_plus_average_finals()
    {
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits);
        vm.BandPreset = "1 – 6 GHz";
        vm.AddBandCommand.Execute(null);

        var t = vm.Edited();
        Assert.Equal(2, t.Bands.Count);
        var b = t.Bands[1];
        Assert.Equal((1e9, 6e9, 1e6, 500e3), (b.StartHz, b.StopHz, b.RbwHz, b.StepHz));
        Assert.Equal("Bilog", b.AntennaFactor);
        Assert.Equal(new[] { "Cable", "Preamp" }, b.Factors);
        Assert.Equal(new[] { EmissionsDetector.Peak, EmissionsDetector.CisprAverage }, b.Finals.Select(f => f.Detector));
        Assert.Same(vm.Selected, vm.Bands[1]);
        // the test tables stop at 1.1 GHz: the plan says so and does not let a run find it
        Assert.Contains(vm.PlanProblems, p => p.Contains("factor 'Cable' covers 20–1100 MHz, not 6000 MHz"));
    }

    [Fact]
    public void Bands_move_duplicate_and_remove_and_the_last_polarisation_cannot_be_unticked_into_a_save()
    {
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits);
        vm.DuplicateCommand.Execute(null);
        Assert.Equal("30-1000 (copy)", vm.Bands[1].Name);
        vm.UpCommand.Execute(null);
        Assert.Equal("30-1000 (copy)", vm.Bands[0].Name);
        vm.RemoveCommand.Execute(null);
        Assert.Equal("30-1000", vm.Bands.Single().Name);

        vm.Horizontal = false;
        vm.Vertical = false;
        Assert.False(vm.CanSave);
        vm.Vertical = true;
        Assert.Equal(new[] { "V" }, vm.Edited().Polarizations);
    }

    [Fact]
    public void Prescan_positions_are_read_as_lists_checked_against_the_ranges_and_written_back()
    {
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits);
        Assert.Equal(("", ""), (vm.PrescanHeights, vm.PrescanAngles));
        Assert.False(vm.Edited().MovesPositioner);

        vm.PrescanHeights = "1, 2; 3 4";
        Assert.Equal(new[] { 1.0, 2, 3, 4 }, vm.Edited().PrescanHeightsM);
        Assert.True(vm.Edited().MovesPositioner);
        vm.PrescanHeights = "1, two";
        Assert.False(vm.CanSave);
        Assert.Contains(vm.Problems, p => p.Contains("prescan mast heights (m): 'two' is not a number"));
        vm.PrescanHeights = "1, 4.5";
        Assert.True(vm.CanSave); // a plan problem does not prevent the save: the run refuses it
        Assert.Contains(vm.PlanProblems, p => p.Contains("prescan height 4.5 m is outside the mast range"));

        vm.PrescanHeights = "1, 2";
        vm.PrescanAngles = "0, 90";
        Assert.Contains(vm.PlanProblems, p => p.Contains("no turntable range"));
        vm.LimitPositioner = true;
        vm.TurntableMin = "0";
        vm.TurntableMax = "359";
        Assert.Empty(vm.PlanProblems);
        var t = vm.Edited();
        Assert.Equal(new[] { 0.0, 90 }, t.PrescanAnglesDeg);
        Assert.Equal(4, t.PrescanPositions().Count);

        // and it goes back into the editor as typed
        var again = new EmissionsTemplateEditorViewModel(t, Factors, Limits);
        Assert.Equal(("1, 2", "0, 90"), (again.PrescanHeights, again.PrescanAngles));

        // the motion: a stop at each position (the default), or continuous motion with the receiver in max hold — swept bands only
        Assert.Equal(EmissionsPrescanMotion.Positions, vm.PrescanMotion);
        Assert.Equal(2, vm.MotionChoices.Count);
        vm.PrescanMotion = EmissionsPrescanMotion.Continuous;
        Assert.Contains(vm.PlanProblems, p => p.Contains("must have a swept band"));
        vm.Bands[0].ScanType = EmissionsScanType.Swept;
        Assert.Empty(vm.PlanProblems);
        Assert.Equal(EmissionsPrescanMotion.Continuous, vm.Edited().PrescanMotion);
        Assert.Equal(EmissionsPrescanMotion.Continuous, new EmissionsTemplateEditorViewModel(vm.Edited(), Factors, Limits).PrescanMotion);
    }

    [Fact]
    public void A_band_is_stepped_unless_swept_is_chosen_and_the_sweep_time_is_read_back_or_left_to_the_standard()
    {
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits);
        var b = vm.Bands.Single();
        Assert.Equal(EmissionsScanType.Stepped, b.ScanType);
        Assert.False(b.IsSwept);
        Assert.Equal("", b.SweepTimeS);
        Assert.Equal(3, vm.ScanTypes.Count);
        Assert.False(b.IsAnalyzer);
        Assert.Equal("5", b.Sweeps); // TDK's states have five

        b.ScanType = EmissionsScanType.Swept;
        Assert.True(b.IsSwept);
        var band = vm.Edited().Bands[0];
        Assert.Equal((EmissionsScanType.Swept, 0.0), (band.ScanType, band.SweepTimeS)); // empty: the minimum of Table 1, 0.97 s here
        Assert.Equal(0.97, band.EffectiveSweepTimeS, 9);
        Assert.Contains(vm.Warnings, w => w.Contains("sees an emission only while the sweep passes"));

        b.SweepTimeS = "2";
        Assert.Equal(2, vm.Edited().Bands[0].SweepTimeS);
        b.SweepTimeS = "x";
        Assert.False(vm.CanSave);
        Assert.Contains(vm.Problems, p => p.Contains("sweep time (s) 'x' is not a number"));
        b.SweepTimeS = "-1";
        Assert.False(vm.CanSave);
        Assert.Contains(vm.Problems, p => p.Contains("cannot be negative"));
        b.SweepTimeS = "0.5";
        Assert.True(vm.CanSave);
        Assert.Contains(vm.Warnings, w => w.Contains("faster than CISPR 16-2-3 Table 1"));

        var again = new EmissionsTemplateEditorViewModel(vm.Edited(), Factors, Limits).Bands.Single();
        Assert.Equal((EmissionsScanType.Swept, "0.5"), (again.ScanType, again.SweepTimeS));

        // the analyzer: the sweep time still applies, and the video bandwidth and the sweeps apply with it
        b.ScanType = EmissionsScanType.Analyzer;
        Assert.True(b.IsSwept);
        Assert.True(b.IsAnalyzer);
        b.VbwKhz = "0.03";
        b.Sweeps = "5";
        var analyzer = vm.Edited().Bands[0];
        Assert.Equal((EmissionsScanType.Analyzer, 30.0, 5), (analyzer.ScanType, analyzer.VbwHz, analyzer.SweepCount));
        Assert.Contains(vm.Warnings, w => w.Contains("narrower than the 120 kHz resolution bandwidth"));
        b.Sweeps = "x";
        Assert.False(vm.CanSave);
        Assert.Contains(vm.Problems, p => p.Contains("sweeps 'x' is not a whole number"));
        b.Sweeps = "5";
        b.VbwKhz = "";
        Assert.True(vm.CanSave);
        Assert.Equal(0, vm.Edited().Bands[0].VbwHz);
    }

    [Fact]
    public void The_Table_4_button_fills_the_prescan_heights_for_the_distance_and_polarisations()
    {
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits); // no distance stated
        vm.Table4HeightsCommand.Execute(null);
        Assert.Equal("", vm.PrescanHeights);
        Assert.Contains("neither", vm.Table4Note);

        vm.MeasurementDistance = "3 m";
        vm.Table4HeightsCommand.Execute(null);
        Assert.Equal("1, 1.5, 2, 2.5", vm.PrescanHeights);
        Assert.Contains("Table 4 for 3 m, H and V", vm.Table4Note);
        Assert.DoesNotContain(vm.Warnings, w => w.Contains("Table 4"));

        vm.MeasurementDistance = "10 m";
        vm.Vertical = false;
        vm.Table4HeightsCommand.Execute(null);
        Assert.Equal("1, 1.5, 2.5, 4", vm.PrescanHeights);
        Assert.Contains("10 m, H", vm.Table4Note);

        // at more than 1 GHz the table has nothing: the antenna points at the source
        vm.Bands[0].StartMhz = "1800";
        vm.Bands[0].StopMhz = "8000";
        vm.Table4HeightsCommand.Execute(null);
        Assert.Contains("no band here is in that range", vm.Table4Note);
    }

    [Fact]
    public void Positioner_limits_are_kept_only_when_ticked_and_checked_like_the_plan_checks_them()
    {
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits);
        Assert.Null(vm.Edited().Positioner);
        vm.LimitPositioner = true;
        vm.MastMax = "0.5"; // less than the minimum (5 m is a range now: the station's mast travel limits it, not 4 m)
        Assert.Contains(vm.PlanProblems, p => p.Contains("mast range"));
        vm.MastMax = "3.5";
        vm.TurntableMin = "0";
        Assert.Contains(vm.PlanProblems, p => p.Contains("both TurntableMinDeg and TurntableMaxDeg"));
        vm.TurntableMax = "360";
        var p = vm.Edited().Positioner!;
        Assert.Equal((1.0, 3.5, 0.0, 360.0), (p.MastMinM, p.MastMaxM, p.TurntableMinDeg!.Value, p.TurntableMaxDeg!.Value));
        Assert.Empty(vm.PlanProblems);
    }

    [Fact]
    public void The_presets_set_a_band_and_the_motion_TDKs_way_and_the_cards_say_what_they_do()
    {
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits);
        var b = vm.Bands.Single();
        // the second line of the band card and the sentence of the scan follow the values as typed
        Assert.Contains("120 kHz RBW · 60 kHz step · 16,167 pts · stepped · quasi-peak", b.Subtitle);
        Assert.Contains("a dwell of 1 ms", b.ScanSummary);
        b.StepKhz = "x";
        Assert.Contains("not a number", b.Subtitle);
        b.StepKhz = "60";

        b.TdkWayCommand.Execute(null);
        Assert.Equal((EmissionsScanType.Analyzer, "5", "", ""), (b.ScanType, b.Sweeps, b.VbwKhz, b.SweepTimeS));
        Assert.Contains("spectrum analyzer sweeps 16,167 points", b.ScanSummary);
        Assert.Contains("analyzer", b.Subtitle);
        b.SweptCommand.Execute(null);
        Assert.Equal(EmissionsScanType.Swept, b.ScanType);
        Assert.Contains("sweeps 16,167 points", b.ScanSummary);
        b.SteppedCommand.Execute(null);
        Assert.Equal(EmissionsScanType.Stepped, b.ScanType);

        // the antenna card: nothing moves until positions are given. TDK's way fills them in and makes every stepped band an analyzer band
        Assert.False(vm.IsMoving);
        Assert.StartsWith("The run moves nothing", vm.PositionerSummary);
        vm.TdkMotionCommand.Execute(null);
        Assert.True(vm.IsMoving);
        Assert.Equal(("1, 2, 3, 4", "0, 359", EmissionsPrescanMotion.Continuous), (vm.PrescanHeights, vm.PrescanAngles, vm.PrescanMotion));
        Assert.True(vm.LimitPositioner);
        Assert.Equal(("0", "359"), (vm.TurntableMin, vm.TurntableMax));
        Assert.Equal(EmissionsScanType.Analyzer, b.ScanType);
        Assert.Contains("continuously through mast 1, 2, 3, 4 m × turntable 0, 359°", vm.PositionerSummary);
        Assert.True(vm.CanSave);
        var t = vm.Edited();
        Assert.True(t.PrescanIsContinuous);
        Assert.Equal(new[] { 1.0, 2, 3, 4 }, t.PrescanHeightsM);
        Assert.Empty(vm.PlanProblems);

        vm.StandStillCommand.Execute(null);
        Assert.False(vm.IsMoving);
        Assert.Empty(vm.Edited().PrescanHeightsM);
        Assert.StartsWith("The run moves nothing", vm.PositionerSummary);

        // a band without a name gets its name from its range, in the list and in the file
        b.Name = "";
        Assert.StartsWith("30 MHz - 1 GHz · ", b.Title);
        Assert.Equal("30 MHz - 1 GHz", vm.Edited().Bands[0].Name);
        b.StopMhz = "3600";
        Assert.Equal("30 MHz - 3.6 GHz", vm.Edited().Bands[0].Name);
        b.StopMhz = "x";
        Assert.StartsWith("(unnamed band) · ", b.Title);
        b.StopMhz = "1000";
    }

    [Fact]
    public void The_heights_and_angles_are_chips_that_follow_the_text_and_write_it()
    {
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits);
        // the editor offers the usual values, and none is on
        Assert.Equal(new[] { "1 m", "1.5 m", "2 m", "2.5 m", "3 m", "3.5 m", "4 m" }, vm.HeightChips.Select(c => c.Label));
        Assert.Equal(new[] { 0.0, 45, 90, 135, 180, 225, 270, 315, 359 }, vm.AngleChips.Select(c => c.Value));
        Assert.All(vm.HeightChips, c => Assert.False(c.IsSelected));

        // clicks on chips write the list, in order, for any order of the clicks
        vm.HeightChips.Single(c => c.Value == 3).IsSelected = true;
        vm.HeightChips.Single(c => c.Value == 1).IsSelected = true;
        vm.AngleChips.Single(c => c.Value == 359).IsSelected = true;
        vm.AngleChips.Single(c => c.Value == 0).IsSelected = true;
        Assert.Equal(("1, 3", "0, 359"), (vm.PrescanHeights, vm.PrescanAngles));
        Assert.True(vm.IsMoving);
        Assert.Equal(new[] { 1.0, 3 }, vm.Edited().PrescanHeightsM);
        vm.HeightChips.Single(c => c.Value == 3).IsSelected = false;
        Assert.Equal("1", vm.PrescanHeights);

        // the text (a preset, Table 4) sets the chips, and a value that is not offered becomes its own chip
        vm.TdkMotionCommand.Execute(null);
        Assert.Equal(new[] { 1.0, 2, 3, 4 }, vm.HeightChips.Where(c => c.IsSelected).Select(c => c.Value));
        Assert.Equal(new[] { 0.0, 359 }, vm.AngleChips.Where(c => c.IsSelected).Select(c => c.Value));
        vm.PrescanHeights = "1.2, 2";
        var odd = Assert.Single(vm.HeightChips, c => !c.IsStandard);
        Assert.Equal(("1.2 m", true), (odd.Label, odd.IsSelected));
        Assert.Equal(8, vm.HeightChips.Count);
        odd.IsSelected = false; // when it is set to off, a typed chip goes away
        Assert.Equal(7, vm.HeightChips.Count);
        Assert.Equal("2", vm.PrescanHeights);

        // the + box adds one (nothing for a text that is not a number), and then becomes empty
        vm.NewHeight = "x";
        vm.AddHeightCommand.Execute(null);
        Assert.Equal("2", vm.PrescanHeights);
        vm.NewHeight = "2.7";
        vm.AddHeightCommand.Execute(null);
        Assert.Equal(("2, 2.7", ""), (vm.PrescanHeights, vm.NewHeight));
        Assert.Contains(vm.HeightChips, c => c.Value == 2.7 && c.IsSelected && !c.IsStandard);
        vm.NewAngle = "22.5";
        vm.AddAngleCommand.Execute(null);
        Assert.Equal("0, 22.5, 359", vm.PrescanAngles);
        Assert.True(vm.CanSave);
    }

    [Fact]
    public void The_Analyzer_tabs_settings_round_trip_and_an_empty_reference_level_is_TDKs()
    {
        // the lab's list of 2026-10-23, item 7: the receiver's own settings are on their own tab — detector, reference level, preamp and its band
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits);
        var b = vm.Bands.Single();
        Assert.Equal("", b.ReferenceLevelDbuv); // TDK's 100 dBµV, not written into the template
        Assert.Equal(EmissionsDetector.Peak, b.ScanDetector);
        Assert.Null(vm.Edited().Bands[0].ReferenceLevelDbuv);
        Assert.Contains(vm.PreampBands, p => p.Value == EmissionsPreampBand.Full && p.Label.Contains("default"));

        b.ReferenceLevelDbuv = "90";
        b.InternalPreamp = true;
        b.InternalPreampBand = EmissionsPreampBand.Low;
        b.ScanDetector = EmissionsDetector.QuasiPeak;
        var band = vm.Edited().Bands[0];
        Assert.Equal(90, band.ReferenceLevelDbuv);
        Assert.True(band.InternalPreamp);
        Assert.Equal(EmissionsPreampBand.Low, band.InternalPreampBand);
        Assert.Equal(EmissionsDetector.QuasiPeak, band.ScanDetector);
        // read back into a new editor, the values are the same
        var again = new EmissionsTemplateEditorViewModel(vm.Edited(), Factors, Limits).Bands.Single();
        Assert.Equal(("90", EmissionsPreampBand.Low, EmissionsDetector.QuasiPeak), (again.ReferenceLevelDbuv, again.InternalPreampBand, again.ScanDetector));

        b.ReferenceLevelDbuv = "x";
        Assert.True(vm.CanSave); // a stepped band: the box is disabled and keeps the loaded value — a box that is not accessible never prevents Save
        b.ScanType = EmissionsScanType.Analyzer;
        Assert.False(vm.CanSave);
        Assert.Contains(vm.Problems, p => p.Contains("reference level (dBµV) 'x' is not a number"));
        b.ReferenceLevelDbuv = "";
        Assert.True(vm.CanSave);
    }

    [Fact]
    public void The_templates_mast_and_turntable_speeds_round_trip_and_are_checked()
    {
        // the lab's list of 2026-10-23, item 14: a speed for each axis in the template (empty = the setting of the Positioner tab)
        var vm = new EmissionsTemplateEditorViewModel(Template(), Factors, Limits);
        Assert.Equal(("", ""), (vm.MastSpeed, vm.TurntableSpeed));
        vm.MastSpeed = "2";
        var p = vm.Edited().Positioner!;
        Assert.Equal((2, (int?)null), (p.MastSpeed, p.TurntableSpeed));
        vm.TurntableSpeed = "5"; // outside 0–3: a problem of the plan, not an input error — it is saved, and a run refuses it
        Assert.Contains(vm.Problems, x => x.Contains("turntable speed 5 is not one of the controller's 0–3"));
        Assert.True(vm.CanSave);
        vm.TurntableSpeed = "x";
        Assert.False(vm.CanSave);
        Assert.Contains(vm.Problems, x => x.Contains("turntable speed 'x' is not a whole number"));
        vm.TurntableSpeed = "1";
        var again = new EmissionsTemplateEditorViewModel(vm.Edited(), Factors, Limits);
        Assert.Equal(("2", "1"), (again.MastSpeed, again.TurntableSpeed));
        Assert.Equal((2, 1), (again.Edited().Positioner!.MastSpeed, again.Edited().Positioner!.TurntableSpeed));
    }
}
