using System.IO;
using Caffeinated.App;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>
/// The model of the Emissions window on the simulated MXE: what it says is necessary for a template, the rehearsal
/// from Run to record, what it refuses, and that the buttons come back when a run stops.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class EmissionsWindowTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "caffeinated-app-emi-" + Guid.NewGuid().ToString("n"));
    private readonly CaffeinatedDataLayout _data;

    public EmissionsWindowTests()
    {
        _data = new CaffeinatedDataLayout(_temp);
        EmissionsFactor Flat(string name, EmissionsFactorKind kind, double db) => new()
        {
            Name = name, Kind = kind, Points = { new CorrectionPoint(20e6, db), new CorrectionPoint(1.1e9, db) }
        };
        JsonStore.Save(Path.Combine(_data.Tables, "AF.factor.json"), Flat("AF", EmissionsFactorKind.AntennaFactor, 15));
        JsonStore.Save(Path.Combine(_data.Tables, "Cable.factor.json"), Flat("Cable", EmissionsFactorKind.CableLoss, 2));
        JsonStore.Save(Path.Combine(_data.Tables, "Preamp.factor.json"), Flat("Preamp", EmissionsFactorKind.PreampGain, 24));
        JsonStore.Save(Path.Combine(_data.Tables, "Class B.limit.json"), new LimitLine
        {
            Name = "Class B",
            Points = { new(30e6, 40), new(88e6, 40), new(88e6, 43.52), new(216e6, 43.52), new(216e6, 46.02), new(960e6, 46.02), new(960e6, 53.98), new(1e9, 53.98) }
        });
        Template("Lab 3 m", "Cable");
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_temp)) Directory.Delete(_temp, true); } catch (IOException) { }
    }

    private void Template(string name, params string[] factors)
    {
        var t = new EmissionsTemplate
        {
            Name = name, Standard = "FCC 15 Class B",
            Bands =
            {
                new EmissionsBand
                {
                    Name = "30-1000", StartHz = 30e6, StopHz = 1e9, RbwHz = 120e3, StepHz = 60e3, DwellS = 0.001, AttenuationDb = 10,
                    AntennaFactor = "AF", Factors = factors.Concat(new[] { "Preamp" }).ToList(), ScanLimitName = "Class B",
                    Finals = { new EmissionsFinal { Detector = EmissionsDetector.QuasiPeak, LimitName = "Class B", DwellS = 1 } }
                }
            }
        };
        JsonStore.Save(Path.Combine(_data.Templates, CaffeinatedDataLayout.SafeFile(name) + ".emissions.json"), t);
    }

    private EmissionsViewModel NewVm() => new(_data, new AppSettings(), new AuditLog(_data));

    [Fact]
    public void A_template_whose_tables_are_all_in_CaffeinatedData_is_ready_and_lists_each_table_found()
    {
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.First(t => t.Template.Name == "Lab 3 m");

        Assert.True(vm.Plan!.Ok);
        Assert.Empty(vm.PlanProblems);
        Assert.Equal(new[] { "AF", "Cable", "Preamp", "Class B" }, vm.Tables.Select(t => t.Name).Distinct());
        Assert.All(vm.Tables, t => Assert.True(t.Found));
        Assert.True(vm.RunCommand.CanExecute(null));
        Assert.Contains("rehearse", vm.Summary);
    }

    [Fact]
    public void A_missing_table_is_named_and_the_run_is_not_offered()
    {
        Template("Broken", "No such cable");
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.First(t => t.Template.Name == "Broken");

        Assert.False(vm.Plan!.Ok);
        Assert.Contains(vm.PlanProblems, p => p.Contains("No such cable"));
        Assert.Contains(vm.Tables, t => t.Name == "No such cable" && !t.Found);
        Assert.False(vm.RunCommand.CanExecute(null));
        Assert.Equal("crit", vm.Severity);
    }

    [Fact]
    public async Task A_rehearsal_scans_measures_records_and_gives_the_window_back()
    {
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.First(t => t.Template.Name == "Lab 3 m");

        await vm.RunAsync();

        Assert.False(vm.IsRunning);
        Assert.True(vm.IsIdle);
        Assert.Equal("FAIL", vm.LastRun!.Verdict); // the staged spectrum puts one emission at 2 dB more than the limit
        Assert.Equal(2, vm.Scans.Count);
        Assert.Equal(5, vm.Finals.Count);
        Assert.Single(vm.Finals, f => !f.Pass);
        Assert.Equal("crit", vm.Severity);
        Assert.StartsWith("FAIL (rehearsal)", vm.Summary);
        Assert.True(File.Exists(Path.Combine(vm.LastRecord, "report.html")));
        Assert.EndsWith("REHEARSAL", vm.LastRecord);
        Assert.Single(vm.Records);
        Assert.Equal(1, vm.RunFraction);
    }

    [Fact]
    public async Task Cancel_at_a_position_prompt_ends_the_run_aborted_with_its_record()
    {
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.First(t => t.Template.Name == "Lab 3 m");
        vm.PromptInRehearsal = true;
        vm.PeakSelection = EmissionsViewModel.SelectAutomatic; // the position prompts only, not the final points
        var asked = 0;
        vm.PromptPosition = _ => ++asked == 1; // OK for H, Cancel for V

        await vm.RunAsync();

        Assert.Equal(2, asked);
        Assert.Equal("aborted", vm.LastRun!.Outcome);
        Assert.Single(vm.Scans);
        Assert.True(Directory.Exists(vm.LastRecord));
    }

    [Fact]
    public async Task A_real_receiver_is_not_touched_without_a_yes_and_an_unreachable_one_records_nothing()
    {
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.First(t => t.Template.Name == "Lab 3 m");
        vm.Source = EmissionsViewModel.SourceNetwork;
        Assert.False(vm.RunCommand.CanExecute(null)); // no address yet

        vm.Address = "tcp://127.0.0.1:1"; // nothing listens there
        string? asked = null;
        vm.Confirm = (text, _) => { asked = text; return false; };
        await vm.RunAsync();
        Assert.Contains("CHANGES the receiver's settings", asked);
        Assert.Empty(vm.LogLines); // the answer was no: nothing started

        vm.Confirm = (_, _) => true;
        string? told = null;
        vm.Tell = (text, _) => told = text;
        await vm.RunAsync();
        Assert.True(told?.Contains("The program cannot connect to the receiver") == true, $"told: {told} | summary: {vm.Summary} | log: {string.Join(" / ", vm.LogLines)}");
        Assert.Equal("crit", vm.Severity);
        Assert.False(vm.IsRunning);
        Assert.Empty(vm.Records);
    }

    [Fact]
    public async Task Check_receiver_reads_the_simulated_MXE_and_changes_nothing()
    {
        var vm = NewVm();
        await vm.CheckReceiverAsync();

        Assert.Contains(vm.ReceiverFacts, f => f.Key == "Receiver" && f.Value.Contains("N9038A"));
        Assert.Contains("nothing was changed", vm.ReceiverSummary);
        Assert.True(vm.IsIdle);
    }

    [Fact]
    public void An_example_becomes_a_lab_template_by_copy_never_by_editing_the_example()
    {
        var examples = Path.Combine(AppContext.BaseDirectory, "emissions");
        if (!Directory.Exists(examples) || Directory.GetFiles(examples, "*.emissions.json").Length == 0) return; // shipped beside caffeinated.exe
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.First(t => t.IsExample);
        var before = File.ReadAllText(vm.SelectedTemplate.Path);
        var example = vm.SelectedTemplate.Path;
        var exampleId = vm.SelectedTemplate.Template.Id;
        vm.AskEditTemplate = editor => { editor.Description = "the lab's chamber"; return editor.Edited(); };

        vm.EditTemplateCommand.Execute(null);

        Assert.False(vm.SelectedTemplate!.IsExample);
        Assert.StartsWith(_data.Templates, vm.SelectedTemplate.Path);
        Assert.NotEqual(exampleId, vm.SelectedTemplate.Template.Id);
        Assert.Equal("the lab's chamber", vm.SelectedTemplate.Template.Description);
        Assert.Equal(before, File.ReadAllText(example));
        Assert.Contains(new AuditLog(_data).Read(), e => e.Action == "emissions-template.created" && e.Detail.Contains("copied from the example"));
    }

    [Fact]
    public async Task Check_positioner_reads_both_simulated_channels_and_a_GPIB_number_becomes_its_VISA_address()
    {
        var vm = NewVm();
        Assert.True(vm.CheckPositionerCommand.CanExecute(null));
        await vm.CheckPositionerAsync();
        Assert.Equal(new[] { "Mast", "Turntable" }, vm.PositionerFacts.Select(f => f.Key));
        Assert.Contains("height", vm.PositionerFacts[0].Value);
        Assert.Contains("angle", vm.PositionerFacts[1].Value);
        Assert.Contains("nothing was changed", vm.PositionerSummary);
        Assert.True(vm.IsIdle);

        Assert.Equal("visa://GPIB0::22::INSTR", EmissionsViewModel.GpibUri("22"));
        Assert.Equal("visa://GPIB0::9::INSTR", EmissionsViewModel.GpibUri("GPIB0::9"));
        Assert.Equal("visa://GPIB0::9::INSTR", EmissionsViewModel.GpibUri("visa://GPIB0::9::INSTR"));

        vm.PositionerSource = EmissionsViewModel.PositionerGpib;
        foreach (var c in vm.Channels) c.Address = "";
        Assert.False(vm.CheckPositionerCommand.CanExecute(null));
    }

    [Fact]
    public async Task Find_instruments_on_the_simulated_chamber_suggests_every_role_and_both_masts()
    {
        var vm = NewVm();
        var finder = new InstrumentFinderViewModel(vm.PositionerTwin, simulated: true);
        await finder.ScanAsync();

        Assert.Equal(4, finder.Rows.Count);
        Assert.Equal(new[] { Caffeinated.Drivers.EmissionsRole.Receiver, Caffeinated.Drivers.EmissionsRole.Tower, Caffeinated.Drivers.EmissionsRole.Tower, Caffeinated.Drivers.EmissionsRole.Turntable },
                     finder.Rows.Select(r => r.Role));
        Assert.Equal("sc99v-tower", finder.Rows[1].Address.Replace("virtual://", ""));
        Assert.Contains("4 matched to the emissions set-up", finder.Status);
        Assert.Null(finder.Clash());
        Assert.Equal(new[] { "", "Mast sc99v-tower", "Mast sc99v-tower2", "Turntable sc99v-turntable" }, finder.Rows.Select(r => r.Name));

        // two masts with the same name, or two receivers, are ambiguous
        finder.Rows[2].Name = "mast SC99V-TOWER";
        Assert.Contains("Give each channel a different name", finder.Clash());
        finder.Rows[1].Name = "3 m";
        finder.Rows[2].Name = "10 m";
        Assert.Null(finder.Clash());
        finder.Rows[3].Role = Caffeinated.Drivers.EmissionsRole.Receiver;
        Assert.Contains("more than one instrument", finder.Clash());
        finder.Rows[3].Role = Caffeinated.Drivers.EmissionsRole.Turntable;
        Assert.Equal("Turntable sc99v-turntable", finder.Rows[3].Name); // the suggested name comes back with the role

        var a = finder.Assignment();
        Assert.Equal(new[] { ("3 m", false), ("10 m", false), ("Turntable sc99v-turntable", true) }, a.Channels.Select(c => (c.Name, c.IsTurntable)));
    }

    [Fact]
    public void A_channel_found_again_keeps_the_name_the_station_gave_it()
    {
        var known = new[] { new EmiPositionerChannel { Name = "10 m", Address = "30" } };
        var hit = new Caffeinated.Drivers.ScanHit("visa://GPIB0::30::INSTR", "SC,110V,L,09", "");
        var row = new FoundInstrumentRow(new Caffeinated.Drivers.EmissionsCandidate(hit, "Sunol positioner channel", Caffeinated.Drivers.EmissionsRole.Tower),
            uri => known.FirstOrDefault(k => EmissionsViewModel.GpibUri(k.Address) == uri)?.Name);
        Assert.Equal("10 m", row.Name);
    }

    [Fact]
    public void Use_these_names_the_masts_switches_to_the_real_instruments_and_keeps_them()
    {
        var vm = NewVm();
        vm.ApplyInstruments(new EmissionsAssignment(false, "visa://GPIB0::18::INSTR", new[]
        {
            new FoundChannel("3 m", false, "visa://GPIB0::22::INSTR"),
            new FoundChannel("10 m", false, "visa://GPIB0::30::INSTR"),
            new FoundChannel("Turntable", true, "visa://GPIB0::9::INSTR"),
        }));

        Assert.Equal(EmissionsViewModel.SourceNetwork, vm.Source);
        Assert.Equal("visa://GPIB0::18::INSTR", vm.ReceiverUri);
        Assert.Equal(EmissionsViewModel.PositionerGpib, vm.PositionerSource);
        // the mast that is already at GPIB 22 gets its name; GPIB 30 is added; there is still one turntable
        Assert.Equal(new[] { "3 m", "10 m" }, vm.Masts.Select(m => m.Name));
        Assert.Single(vm.Turntables);
        Assert.Equal("3 m", vm.SelectedMast?.Name);
        var saved = AppSettings.Load(_data);
        Assert.Equal("visa://GPIB0::18::INSTR", saved.EmiReceiverAddress);
        Assert.Equal(new[] { "3 m", "Turntable", "10 m" }, saved.EmiPositioners!.Select(c => c.Name));
        Assert.Equal("visa://GPIB0::30::INSTR", saved.EmiPositioners!.Single(c => c.Name == "10 m").Address);

        // a turntable found at another address is added to the station; nothing else changes
        vm.ApplyInstruments(new EmissionsAssignment(false, null, new[] { new FoundChannel("Turntable 2", true, "visa://GPIB0::7::INSTR") }));
        Assert.Equal(2, vm.Turntables.Count);
        Assert.Equal("Turntable", vm.SelectedTurntable?.Name);
        Assert.Equal("visa://GPIB0::18::INSTR", vm.ReceiverUri);

        // a new window on this PC reads them back
        var again = new EmissionsViewModel(_data, AppSettings.Load(_data), new AuditLog(_data));
        Assert.Equal(new[] { "3 m", "10 m" }, again.Masts.Select(m => m.Name));
    }

    private EmissionsViewModel JogVm()
    {
        var vm = NewVm();
        vm.PositionerTwin.Sc99v.TimeScale = 50; // the mast of the twin at 5 m/s: the tests do not wait for it
        return vm;
    }

    [Fact]
    public async Task A_click_steps_the_mast_GOTO_goes_to_a_height_and_the_antenna_turns()
    {
        var vm = JogVm();
        await vm.NudgeAsync("up");
        Assert.Equal("1.10 m · antenna H", vm.TowerReading);
        Assert.False(vm.MotionFailed, vm.MotionText);

        vm.TowerGotoM = "2.5";
        await vm.GotoAsync(Caffeinated.Drivers.Sunol.Sc99vAxis.Tower);
        Assert.StartsWith("2.50 m", vm.TowerReading);

        await vm.PolarizeAsync("V");
        Assert.Equal("2.50 m · antenna V", vm.TowerReading);

        // a step that goes past the top stops at the top; at the top, another step is refused
        vm.TowerStepCm = "300";
        await vm.NudgeAsync("up");
        Assert.StartsWith("4.00 m", vm.TowerReading);
        await vm.NudgeAsync("up");
        Assert.True(vm.MotionFailed);
        Assert.Contains("already at the upper end", vm.MotionText);
        Assert.True(vm.IsIdle);

        // the twin is the window's own: Check positioner sees where the jog put it
        await vm.CheckPositionerAsync();
        Assert.Contains("height 4.00 m, antenna V", vm.PositionerFacts[0].Value);
    }

    [Fact]
    public async Task A_held_button_moves_until_let_go_and_a_run_cannot_start_meanwhile()
    {
        var vm = JogVm();
        vm.PositionerTwin.Sc99v.TimeScale = 2; // sufficiently slow to release the button during the move
        var hold = vm.HoldAsync("up");
        var twin = vm.PositionerTwin.Sc99v.Tower;
        for (var i = 0; i < 100 && twin.Position < 120; i++) await Task.Delay(20);
        Assert.True(vm.IsMoving);
        Assert.False(vm.RunCommand.CanExecute(null));
        Assert.False(vm.CanMovePositioner); // one move at a time
        Assert.True(vm.CanJog); // the held button stays available: if it does not, it drops its hold

        vm.ReleaseHold();
        await hold;
        Assert.False(twin.Moving);
        Assert.Contains("released, stop read back", vm.MotionText);
        Assert.InRange(twin.Position, 120, 300);
        Assert.False(vm.IsMoving);
    }

    [Fact]
    public async Task The_turntable_jogs_within_its_soft_limits_and_not_at_all_with_continuous_rotation_on()
    {
        var vm = JogVm();
        await vm.NudgeAsync("cw");
        Assert.Equal("10.0°", vm.TurntableReading);
        vm.TurntableGotoDeg = "-90";
        await vm.GotoAsync(Caffeinated.Drivers.Sunol.Sc99vAxis.Turntable);
        Assert.Equal("-90.0°", vm.TurntableReading);

        vm.PositionerTwin.Sc99v.Turntable.ContinuousRotation = true;
        await vm.NudgeAsync("ccw");
        Assert.True(vm.MotionFailed);
        Assert.Contains("continuous rotation is ON", vm.MotionText);
        Assert.Equal(-90, vm.PositionerTwin.Sc99v.Turntable.Position, 2);
    }

    [Fact]
    public async Task The_chosen_templates_positioner_limits_bound_a_jog()
    {
        var path = Path.Combine(_data.Templates, "narrow.emissions.json");
        var t = JsonStore.Load<EmissionsTemplate>(Path.Combine(_data.Templates, CaffeinatedDataLayout.SafeFile("Lab 3 m") + ".emissions.json"));
        t.Id = Guid.NewGuid().ToString("n");
        t.Name = "Narrow";
        t.Positioner = new EmissionsPositionerLimits { MastMinM = 1, MastMaxM = 2, TurntableMinDeg = 0, TurntableMaxDeg = 90 };
        JsonStore.Save(path, t);
        var vm = JogVm();
        vm.SelectedTemplate = vm.Templates.Single(c => c.Path == path);

        vm.TowerGotoM = "3";
        await vm.GotoAsync(Caffeinated.Drivers.Sunol.Sc99vAxis.Tower);
        Assert.True(vm.MotionFailed);
        Assert.Contains("outside the permitted range", vm.MotionText);

        vm.TurntableStepDeg = "200";
        await vm.NudgeAsync("cw");
        Assert.Equal("90.0°", vm.TurntableReading);
    }

    [Fact]
    public async Task On_the_real_controller_the_first_move_asks_and_a_no_moves_nothing()
    {
        var vm = JogVm();
        vm.PositionerSource = EmissionsViewModel.PositionerGpib; // the station's mast is at TDK's GPIB 22
        var asked = "";
        vm.Confirm = (text, _) => { asked = text; return false; };

        await vm.NudgeAsync("up");

        Assert.Contains("will MOVE", asked);
        Assert.Contains("chamber clear", asked);
        Assert.False(vm.IsMoving);
        Assert.Equal("", vm.MotionText);
    }

    [Fact]
    public async Task STOP_with_nothing_moving_still_stops_both_channels()
    {
        var vm = JogVm();
        vm.PositionerTwin.GetInstrument("sc99v-tower").Handle("GOTO 300");
        await vm.StopMotionAsync();
        Assert.Equal("STOP — Mast: stopped; Turntable: stopped.", vm.MotionText);
        Assert.False(vm.PositionerTwin.Sc99v.Tower.Moving);
    }

    /// <summary>A template the same as "Lab 3 m", measured with the station's mast of <paramref name="mast"/>.</summary>
    private string TemplateWithMast(string name, string mast)
    {
        var path = Path.Combine(_data.Templates, CaffeinatedDataLayout.SafeFile(name) + ".emissions.json");
        var t = JsonStore.Load<EmissionsTemplate>(Path.Combine(_data.Templates, CaffeinatedDataLayout.SafeFile("Lab 3 m") + ".emissions.json"));
        (t.Id, t.Name, t.Mast, t.MeasurementDistance) = (Guid.NewGuid().ToString("n"), name, mast, mast);
        JsonStore.Save(path, t);
        return path;
    }

    /// <summary>The lab's controller: a 3 m and a 10 m mast (GPIB 22 and 30) and a turntable (GPIB 9).</summary>
    private static AppSettings TwoMasts() => new()
    {
        EmiPositioners = new()
        {
            new EmiPositionerChannel { Name = "3 m", Address = "22" },
            new EmiPositionerChannel { Name = "10 m", Address = "30" },
            new EmiPositionerChannel { Name = "Turntable", IsTurntable = true, Address = "9" },
        }
    };

    [Fact]
    public async Task A_template_naming_a_mast_chooses_it_and_the_run_reads_and_records_that_mast()
    {
        var path = TemplateWithMast("Lab 10 m", "10 m");
        var vm = new EmissionsViewModel(_data, TwoMasts(), new AuditLog(_data));
        vm.PositionerTwin.Sc99v.TimeScale = 50;
        // a template that gives no mast name does not change the selection of the tab
        vm.SelectedTemplate = vm.Templates.Single(c => c.Template.Name == "Lab 3 m");
        vm.SelectedMast = vm.Masts[0];
        Assert.Equal("3 m", vm.SelectedMast?.Name);

        vm.SelectedTemplate = vm.Templates.Single(c => c.Path == path);
        Assert.Equal("10 m", vm.SelectedMast?.Name);
        Assert.Contains("mast '10 m'", vm.TemplateSummary);

        // a jog moves the second mast (the second tower of the twin is the substitute for GPIB 30), not the first
        await vm.NudgeAsync("up");
        Assert.False(vm.MotionFailed, vm.MotionText);
        Assert.Equal(110, vm.PositionerTwin.Sc99v.Tower2.Position, 0);
        Assert.Equal(100, vm.PositionerTwin.Sc99v.Tower.Position, 0);

        // the operator can look at the other mast during that time; the run takes the mast of the template again, and records it
        vm.SelectedMast = vm.Masts[0];
        vm.PromptPosition = _ => true;
        vm.PromptInRehearsal = true;
        vm.PeakSelection = EmissionsViewModel.SelectAutomatic;
        await vm.RunAsync();
        var run = vm.LastRun!;
        Assert.Equal("10 m", vm.SelectedMast?.Name);
        Assert.Contains("mast '10 m' at virtual://sc99v-tower2", run.Positioner);
        Assert.NotEmpty(run.Finals);
        Assert.All(run.Finals, f => Assert.Contains("mast '10 m' 1.10 m", f.Position));
        Assert.DoesNotContain(run.Warnings, w => w.Contains("no mast named"));
        Assert.Contains(System.Net.WebUtility.HtmlEncode("mast '10 m' at virtual://sc99v-tower2"), File.ReadAllText(Path.Combine(vm.LastRecord, "report.html")));
    }

    [Fact]
    public void A_template_naming_a_mast_this_station_does_not_have_is_warned_not_refused()
    {
        var path = TemplateWithMast("Lab 10 m", "10 m");
        var vm = NewVm(); // this station: one mast, "Mast"
        vm.SelectedTemplate = vm.Templates.Single(c => c.Path == path);

        Assert.Contains(vm.PlanWarnings, w => w.Contains("no mast named '10 m'"));
        Assert.True(vm.Plan!.Ok);
        Assert.Equal("Mast", vm.SelectedMast?.Name);

        // if the station's mast gets that name, it is the mast of the template now
        vm.Channels.Single(c => !c.IsTurntable).Name = "10 m";
        Assert.DoesNotContain(vm.PlanWarnings, w => w.Contains("no mast named"));
        Assert.Equal(new[] { "10 m", "Turntable" }, AppSettings.Load(_data).EmiPositioners!.Select(c => c.Name));
    }

    [Fact]
    public async Task A_settings_file_from_before_names_its_one_mast_and_turntable_from_their_addresses()
    {
        var old = new AppSettings { EmiTowerAddress = "visa://GPIB0::22::INSTR", EmiTurntableAddress = "visa://GPIB0::9::INSTR" };
        var channels = old.PositionerChannels();
        Assert.Equal(new[] { ("Mast", false, "visa://GPIB0::22::INSTR"), ("Turntable", true, "visa://GPIB0::9::INSTR") },
                     channels.Select(c => (c.Name, c.IsTurntable, c.Address)));
        Assert.Same(channels, old.EmiPositioners);

        // a third mast added in the tab: the simulated controller has only two
        var vm = new EmissionsViewModel(_data, TwoMasts(), new AuditLog(_data));
        vm.AddMastCommand.Execute(null);
        Assert.Equal("Mast", vm.Masts[^1].Name);
        vm.SelectedMast = vm.Masts[^1];
        Assert.Equal("—", vm.TowerReading);
        await vm.NudgeAsync("up");
        Assert.True(vm.MotionFailed);
        Assert.Contains("has no twin", vm.MotionText);
    }

    /// <summary>"Lab 3 m" with prescan positions: a run moves the mast and turntable through them itself.</summary>
    private string TemplateWithPositions(string name, double[] heights, double[] angles)
    {
        var path = Path.Combine(_data.Templates, CaffeinatedDataLayout.SafeFile(name) + ".emissions.json");
        var t = JsonStore.Load<EmissionsTemplate>(Path.Combine(_data.Templates, CaffeinatedDataLayout.SafeFile("Lab 3 m") + ".emissions.json"));
        (t.Id, t.Name) = (Guid.NewGuid().ToString("n"), name);
        t.Positioner = new EmissionsPositionerLimits { TurntableMinDeg = 0, TurntableMaxDeg = 359 };
        t.PrescanHeightsM = heights.ToList();
        t.PrescanAnglesDeg = angles.ToList();
        JsonStore.Save(path, t);
        return path;
    }

    [Fact]
    public async Task A_template_with_prescan_positions_moves_the_simulated_mast_and_turntable_and_starts_each_final_at_its_prescan_maximum()
    {
        var path = TemplateWithPositions("Moving", new[] { 1.0, 2 }, new[] { 0.0, 180 });
        var vm = JogVm();
        vm.SelectedTemplate = vm.Templates.Single(c => c.Path == path);
        Assert.Contains("the run moves the positioner: prescan at 4 position(s)", vm.TemplateSummary);
        Assert.True(vm.Plan!.Ok, string.Join("; ", vm.Plan.Problems));
        vm.PromptInRehearsal = true;
        vm.PeakSelection = EmissionsViewModel.SelectAutomatic;
        var prompts = new List<string>();
        vm.PromptPosition = m => { prompts.Add(m); return true; };

        await vm.RunAsync();

        var run = vm.LastRun!;
        Assert.Equal("complete", run.Outcome);
        // no "set the position" prompt: the run set its own position; the maximise prompts stay, each from the best position of the prescan
        Assert.NotEmpty(prompts);
        Assert.All(prompts, p => Assert.Contains("maximise at", p));
        Assert.All(run.Scans, s => Assert.Equal(4, s.Positions.Count));
        Assert.Equal(new[] { (1.0, 0.0), (1.0, 180.0), (2.0, 180.0), (2.0, 0.0) }, run.Scans[0].Positions.Select(p => (p.MastM!.Value, p.TurntableDeg!.Value)));
        Assert.NotEmpty(run.Finals);
        Assert.All(run.Finals, f => { Assert.StartsWith("started at the prescan maximum (mast ", f.Position); Assert.Contains("maximised by the operator", f.Position); });
        // where the run measured each final, in numbers: the columns of the Finals tab and finals.csv
        Assert.All(run.Finals, f => { Assert.InRange(f.MastM!.Value, 0.9, 2.1); Assert.InRange(f.TurntableDeg!.Value, -2, 182); });
        Assert.Contains(",mast_m,turntable_deg", File.ReadAllText(Path.Combine(vm.LastRecord, "finals.csv")));
        Assert.Contains(run.Warnings, w => w.Contains("moving the mast and turntable itself"));
        Assert.Contains("mast 'Mast' at virtual://sc99v-tower; turntable 'Turntable' at virtual://sc99v-turntable", run.Positioner);
        Assert.NotEqual("—", vm.TowerReading);     // the readouts followed the run's own moves
        Assert.NotEqual("—", vm.TurntableReading);
        Assert.True(File.Exists(Path.Combine(vm.LastRecord, "scan 30-1000 H at 2.00 m 180 deg.csv")));
        Assert.Contains(System.Net.WebUtility.HtmlEncode("mast 1, 2 m × turntable 0, 180°"), File.ReadAllText(Path.Combine(vm.LastRecord, "report.html")));
        Assert.True(vm.IsIdle);
        Assert.Equal(50, vm.PositionerTwin.Sc99v.Tower.TimeScale); // as JogVm set it: a rehearsal does not change the speed of the twin

        // the station without a mast: the plan says so, and the run refuses before it touches anything
        foreach (var c in vm.Channels.ToList()) c.RemoveCommand.Execute(null);
        Assert.Contains(vm.PlanWarnings, w => w.Contains("this station has no mast"));
        await vm.RunAsync();
        Assert.Equal("refused", vm.LastRun!.Outcome);
        Assert.Contains("no mast is set up", vm.LastRun.OutcomeDetail);
    }

    [Fact]
    public async Task A_continuous_prescan_rehearses_with_the_receiver_in_max_hold_and_the_finals_start_where_each_emission_was_first_seen()
    {
        var path = TemplateWithPositions("Moving max hold", new[] { 1.0, 4 }, new[] { 0.0, 359 });
        var t = JsonStore.Load<EmissionsTemplate>(path);
        t.PrescanMotion = EmissionsPrescanMotion.Continuous;
        t.Bands[0].ScanType = EmissionsScanType.Swept;
        t.Bands[0].StepHz = 50e3;
        JsonStore.Save(path, t);
        var vm = JogVm();
        vm.SelectedTemplate = vm.Templates.Single(c => c.Path == path);
        Assert.True(vm.Plan!.Ok, string.Join("; ", vm.Plan.Problems));
        Assert.Contains("continuously through", vm.TemplateSummary);
        vm.PromptInRehearsal = true;
        vm.PeakSelection = EmissionsViewModel.SelectAutomatic;
        vm.PromptPosition = _ => true;

        await vm.RunAsync();

        var run = vm.LastRun!;
        Assert.Equal("complete", run.Outcome);
        Assert.Equal(2, run.Scans.Count);
        Assert.All(run.Scans, s => { Assert.Contains("in max hold", s.Motion); Assert.All(s.Positions, p => Assert.True(p.Sampled)); });
        Assert.NotEmpty(run.Finals);
        Assert.All(run.Finals, f => Assert.StartsWith("started at the prescan maximum (mast", f.Position));
        Assert.Contains("the receiver in max hold", File.ReadAllText(Path.Combine(vm.LastRecord, "report.html")));
        Assert.True(vm.IsIdle);
    }

    [Fact]
    public async Task A_run_that_moves_the_real_positioner_asks_once_for_the_whole_run_and_a_no_starts_nothing()
    {
        var path = TemplateWithPositions("Moving", new[] { 1.0, 2 }, new[] { 0.0 });
        var vm = JogVm();
        vm.SelectedTemplate = vm.Templates.Single(c => c.Path == path);
        vm.PositionerSource = EmissionsViewModel.PositionerGpib; // a rehearsal on the simulated receiver, with the real controller
        var asked = new List<string>();
        vm.Confirm = (text, _) => { asked.Add(text); return false; };

        await vm.RunAsync();

        var text = Assert.Single(asked);
        Assert.Contains("WILL MOVE BY THEMSELVES for the whole run", text);
        Assert.Contains("the mast 'Mast' and the turntable 'Turntable'", text);
        Assert.Contains("chamber clear", text);
        Assert.Contains("mast 1, 2 m × turntable 0°", text);
        Assert.Null(vm.LastRun);
        Assert.False(vm.IsRunning);
        Assert.Empty(vm.LogLines);
    }

    [Fact]
    public async Task STOP_in_the_Positioner_tab_halts_the_runs_own_move_and_ends_the_run()
    {
        var path = TemplateWithPositions("Moving", new[] { 1.0, 3 }, Array.Empty<double>());
        var vm = NewVm();
        vm.RehearsalTimeScale = 2; // 20 cm/s: the move from 1 to 3 m takes 10 s, sufficient time to press STOP
        vm.SelectedTemplate = vm.Templates.Single(c => c.Path == path);
        var twin = vm.PositionerTwin.Sc99v.Tower;

        var running = vm.RunAsync();
        for (var i = 0; i < 1000 && !(twin.Moving && twin.Position > 101); i++) await Task.Delay(10);
        Assert.True(twin.Moving, vm.RunText);
        await vm.StopMotionAsync();
        await running;

        Assert.Equal("aborted", vm.LastRun!.Outcome);
        Assert.False(twin.Moving);
        Assert.InRange(twin.Position, 100, 300);
        Assert.Contains("ST", vm.PositionerTwin.GetInstrument("sc99v-tower").CommandLog);
        Assert.StartsWith("STOP", vm.MotionText);
        Assert.True(vm.IsIdle);
    }

    [Fact]
    public async Task Measure_all_at_a_maximise_prompt_measures_the_rest_of_the_finals_without_a_pause()
    {
        var vm = NewVm();
        vm.PromptInRehearsal = true;
        vm.PeakSelection = EmissionsViewModel.SelectAutomatic;

        var running = vm.RunAsync();
        // the position prompts of the two scans offer no Measure all
        await WaitPaused(vm);
        Assert.Equal("Scan", vm.PauseButton);
        Assert.False(vm.IsMaximisePause);
        Assert.False(vm.PauseMeasureAllCommand.CanExecute(null));
        vm.PauseContinueCommand.Execute(null);
        await WaitPaused(vm);
        Assert.Equal("Scan", vm.PauseButton);
        vm.PauseContinueCommand.Execute(null);

        // the first maximise prompt offers it: this final now, the rest without a pause
        await WaitPaused(vm);
        Assert.Equal("Measure", vm.PauseButton);
        Assert.True(vm.IsMaximisePause);
        Assert.True(vm.PauseMeasureAllCommand.CanExecute(null));
        vm.PauseMeasureAllCommand.Execute(null);
        Assert.False(vm.IsPaused);
        Assert.True(vm.MeasureRest);
        var prompts = new List<string>();
        while (vm.IsRunning)
        {
            if (vm.IsPaused) { prompts.Add(vm.PauseButton); vm.PauseContinueCommand.Execute(null); }
            await Task.Delay(20);
        }
        await running;

        Assert.Equal("complete", vm.LastRun!.Outcome);
        Assert.DoesNotContain("Measure", prompts);   // no more maximise prompts
        Assert.Contains("Continue", prompts);        // only the turn of the antenna for the finals of the other polarisation
        var points = vm.LastRun.Finals.GroupBy(f => (f.Polarization, f.Hz)).ToList();
        Assert.True(points.Count > 1, $"{points.Count} final point(s)");
        Assert.All(points[0], f => Assert.StartsWith("maximised by the operator", f.Position));
        Assert.All(points.Skip(1).SelectMany(g => g), f => Assert.Equal("not maximised further: the operator chose Measure all", f.Position));
        Assert.Contains(vm.LogLines, l => l.Contains("measured without a pause (Measure all)"));
    }

    /// <summary>Waits for the run to pause for the final points (or to stop).</summary>
    private static async Task WaitChoosing(EmissionsViewModel vm)
    {
        for (var i = 0; i < 300 && !vm.IsChoosingPeaks && vm.IsRunning; i++) await Task.Delay(20);
        Assert.True(vm.IsChoosingPeaks, $"the run did not pause for the final points ({vm.RunText})");
    }

    /// <summary>Waits for the run to pause at a position or maximise prompt (or to stop).</summary>
    private static async Task WaitPaused(EmissionsViewModel vm)
    {
        for (var i = 0; i < 300 && !vm.IsPaused && vm.IsRunning; i++) await Task.Delay(20);
        Assert.True(vm.IsPaused, $"the run did not pause ({vm.RunText})");
    }

    [Fact]
    public async Task The_runs_pauses_are_a_bar_answered_by_Continue_or_Stop_not_a_dialog()
    {
        var vm = NewVm(); // PromptPosition stays null: the same as in the window
        vm.PromptInRehearsal = true;
        vm.PeakSelection = EmissionsViewModel.SelectAutomatic;

        var running = vm.RunAsync();
        await WaitPaused(vm);
        Assert.Equal("Scan", vm.PauseButton);
        Assert.Contains("H: set the position", vm.PauseTitle);
        Assert.True(vm.PauseContinueCommand.CanExecute(null));
        Assert.False(vm.RunCommand.CanExecute(null));
        Assert.True(vm.CanJog); // the Positioner tab works during the pause: that is the purpose of a bar
        vm.PauseContinueCommand.Execute(null);
        Assert.False(vm.IsPaused);

        // the run scans the other polarisation before any final. The finals then start in the polarisation that the antenna is in (V),
        // with no prompt, and the antenna goes back to H for the H finals later
        await WaitPaused(vm);
        Assert.Equal("Scan", vm.PauseButton);
        Assert.Contains("V: set the position", vm.PauseTitle);
        vm.PauseContinueCommand.Execute(null);

        // the first final: maximise — the bar shows the level live, and the mast is jogged from the Positioner tab during that time — then Measure
        await WaitPaused(vm);
        Assert.Equal("Measure", vm.PauseButton);
        Assert.Contains("maximise at", vm.PauseTitle);
        Assert.Contains("V", vm.PauseTitle);
        for (var i = 0; i < 100 && vm.LiveReading.Length == 0; i++) await Task.Delay(50);
        Assert.Contains("peak", vm.LiveReading);
        Assert.Contains("dBµV/m · margin", vm.LiveReading);
        Assert.True(vm.CanMovePositioner);
        vm.PositionerTwin.Sc99v.TimeScale = 50;
        await vm.NudgeAsync("up");
        Assert.False(vm.MotionFailed, vm.MotionText);
        Assert.StartsWith("1.10 m", vm.TowerReading);
        vm.PauseContinueCommand.Execute(null);
        Assert.False(vm.IsPaused);
        // the H finals come with one Continue prompt to turn the antenna, after the V finals
        var turnedToH = false;
        while (vm.IsRunning)
        {
            if (vm.IsPaused)
            {
                if (vm.PauseButton == "Continue") { Assert.Contains("Finals in H polarisation", vm.PauseTitle); turnedToH = true; }
                vm.PauseContinueCommand.Execute(null);
            }
            await Task.Delay(20);
        }
        await running;
        Assert.True(turnedToH, "no prompt to turn the antenna to H before the H finals");
        Assert.Equal("", vm.LiveReading); // it went away with the pause
        Assert.Equal("complete", vm.LastRun!.Outcome);
        Assert.All(vm.LastRun.Finals, f => Assert.StartsWith("maximised by the operator", f.Position));
        Assert.Contains("mast 1.10 m", vm.LastRun.Finals[0].Position); // read from where the jog put it
        Assert.True(vm.CanMovePositioner && vm.CanJog); // idle again: everything is permitted to move
        Assert.True(vm.OpenLastReportCommand.CanExecute(null));
        Assert.True(File.Exists(Caffeinated.Data.SessionReport.LatestIn(vm.LastRecord)));

        // Stop at a pause stops the run immediately
        var again = vm.RunAsync();
        await WaitPaused(vm);
        vm.StopCommand.Execute(null);
        await again;
        Assert.Equal("aborted", vm.LastRun!.Outcome);
        Assert.False(vm.IsPaused);
        Assert.True(vm.IsIdle);
    }

    [Fact]
    public async Task The_chart_follows_the_band_the_run_is_on_and_the_sources_are_remembered()
    {
        var path = Path.Combine(_data.Templates, "two-bands.emissions.json");
        var t = JsonStore.Load<EmissionsTemplate>(Path.Combine(_data.Templates, CaffeinatedDataLayout.SafeFile("Lab 3 m") + ".emissions.json"));
        var low = t.Bands[0];
        var high = JsonStore.Load<EmissionsTemplate>(Path.Combine(_data.Templates, CaffeinatedDataLayout.SafeFile("Lab 3 m") + ".emissions.json")).Bands[0];
        (t.Id, t.Name, low.Name, low.StopHz, high.Name, high.StartHz) = (Guid.NewGuid().ToString("n"), "Two bands", "low", 300e6, "high", 300e6);
        t.Bands.Add(high);
        JsonStore.Save(path, t);
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.Single(c => c.Path == path);
        // the chart offers every band on one axis (the default) and each band alone
        Assert.Equal(3, vm.ChartBands.Count);
        Assert.Null(vm.SelectedBand);
        Assert.StartsWith("All bands", vm.ChartBands[0].Name);
        vm.SelectedBand = vm.Bands[1]; // set to only the incorrect band when the run starts
        Assert.Equal("high", vm.SelectedChartBand!.Name);
        vm.PromptInRehearsal = true;
        vm.PromptPosition = _ => true;
        vm.PeakSelection = EmissionsViewModel.SelectManual;

        var running = vm.RunAsync();
        await WaitChoosing(vm);
        // the run scanned every band and polarisation before the selection, and the chart shows the full run for it
        Assert.Equal(4, vm.Scans.Count);
        Assert.Null(vm.SelectedBand);
        Assert.Contains("Every band and polarisation is scanned", vm.ChoiceTitle);
        Assert.Contains(vm.PeakChoices, c => c.Band == "low");
        Assert.Contains(vm.PeakChoices, c => c.Band == "high" && c.Polarization == "V");
        // Measure none asks first if a suggested point is more than the limit (the run is then INCOMPLETE). The
        // operator says yes here — with the default of Confirm (no) the run waits and does not continue
        var asked = "";
        vm.Confirm = (text, _) => { asked = text; return true; };
        vm.MeasureNoneCommand.Execute(null); // AskForMore is off: the run completes with only the prescans
        await running;
        if (asked.Length > 0) Assert.Contains("over the limit", asked);
        Assert.Equal("complete", vm.LastRun!.Outcome);
        Assert.Empty(vm.LastRun.Finals);

        // the receiver and controller sources belong to this PC, and are kept for the next window
        vm.Source = EmissionsViewModel.SourceNetwork;
        vm.PositionerSource = EmissionsViewModel.PositionerGpib;
        var next = new EmissionsViewModel(_data, AppSettings.Load(_data), new AuditLog(_data));
        Assert.Equal((EmissionsViewModel.SourceNetwork, EmissionsViewModel.PositionerGpib), (next.Source, next.PositionerSource));
        Assert.False(next.IsSimulated);
        Assert.Equal("Not read yet.", next.PositionerSummary);
    }

    [Fact]
    public async Task In_Manual_mode_nothing_is_marked_beforehand_and_the_operator_marks_with_the_cursor_and_Auto_select()
    {
        var vm = NewVm();
        vm.PromptInRehearsal = true;
        vm.PromptPosition = _ => true;
        vm.PeakSelection = EmissionsViewModel.SelectManual;
        vm.AskForMore = true;
        Assert.Equal(EmissionsViewModel.SelectManual, AppSettings.Load(_data).EmiPeakSelection);
        Assert.True(AppSettings.Load(_data).EmiAskForMore);

        var running = vm.RunAsync();
        await WaitChoosing(vm);
        Assert.Contains("select the final points", vm.ChoiceTitle);
        Assert.NotEmpty(vm.PeakChoices);
        Assert.All(vm.PeakChoices, c => Assert.True(!c.Ticked && c.Source == "suggested")); // nothing was marked before
        Assert.False(vm.RunCommand.CanExecute(null));
        Assert.Equal(2, vm.Scans.Count); // both polarisations were scanned before the selection, and both are offered
        Assert.Contains(vm.PeakChoices, c => c.Polarization == "V");
        var scan = vm.Scans.First(); // H: at a point far from all emissions the two traces read the same noise, and the first scan is the one that is used
        var suggested = vm.PeakChoices.Count;

        // the cursor starts on the candidate nearest to the limit (the one that is more than the limit), and says so
        var worst = vm.PeakChoices.MinBy(c => c.Point.MarginDb)!;
        Assert.Same(worst, vm.SelectedChoice);
        Assert.Equal((worst.Hz, worst.Polarization), (vm.CursorHz, vm.CursorPolarization));
        Assert.Contains("not marked", vm.CursorText);
        Assert.Contains("margin -", vm.CursorText);

        // nothing is marked: Measure marked is off and says (0); Auto-select marks the suggestions; one is unmarked manually
        Assert.False(vm.MeasureChosenCommand.CanExecute(null));
        Assert.Equal("Measure marked (0)", vm.MeasureMarkedText);
        vm.AutoSelectCommand.Execute(null);
        Assert.All(vm.PeakChoices, c => Assert.True(c.Ticked));
        Assert.True(vm.MeasureChosenCommand.CanExecute(null));
        Assert.Equal($"Measure marked ({vm.PeakChoices.Count})", vm.MeasureMarkedText);
        Assert.Contains("marked for a final", vm.CursorText);
        vm.PeakChoices[0].Ticked = false;
        Assert.Equal($"Measure marked ({vm.PeakChoices.Count - 1})", vm.MeasureMarkedText); // a tick changed manually is also counted

        // the cursor: a click puts it in position, the arrows move it along the trace, Tab changes the polarisation, Space marks the point at the cursor
        var farHz = scan.Points.OrderByDescending(p => vm.PeakChoices.Min(c => Math.Abs(c.Hz - p.Hz))).First().Hz;
        vm.TogglePolarization();
        Assert.Equal("V", vm.CursorPolarization);
        vm.TogglePolarization();
        Assert.Equal("H", vm.CursorPolarization);
        vm.PlaceCursor(farHz + 7); // between two steps: the cursor goes to the nearest point of the H trace
        Assert.Equal(farHz, vm.CursorHz);
        Assert.Null(vm.SelectedChoice); // no candidate there yet
        var i = scan.Points.FindIndex(p => p.Hz == farHz);
        vm.MoveCursor(3);
        var j = Math.Min(i + 3, scan.Points.Count - 1); // the movement stops at the end of the trace
        Assert.Equal(scan.Points[j].Hz, vm.CursorHz);
        vm.MoveCursor(-3);
        Assert.Equal(scan.Points[Math.Max(j - 3, 0)].Hz, vm.CursorHz);
        var atCursor = vm.CursorHz;
        vm.MarkAtCursor();
        var added = Assert.Single(vm.PeakChoices, c => c.Source == "added");
        Assert.Equal(atCursor, added.Hz);
        Assert.True(added.Ticked);
        Assert.Same(added, vm.SelectedChoice);
        Assert.Contains("marked for a final", vm.CursorText);
        vm.MarkAtCursor(); // Space again unmarks it
        Assert.False(added.Ticked);
        // Ctrl+arrows jump from candidate to candidate (the added one is the last, thus back first), and stop at the ends
        vm.JumpCursor(-1);
        Assert.NotSame(added, vm.SelectedChoice);
        Assert.Equal(vm.SelectedChoice!.Hz, vm.CursorHz);
        vm.JumpCursor(1);
        Assert.Same(added, vm.SelectedChoice);
        vm.JumpCursor(1);
        Assert.Same(added, vm.SelectedChoice);
        vm.AddPeakMhz = (scan.Points[10].Hz / 1e6).ToString("F4", System.Globalization.CultureInfo.InvariantCulture);
        vm.AddPeakCommand.Execute(null);
        Assert.Equal(2, vm.PeakChoices.Count(c => c.Source == "added"));
        Assert.Equal("", vm.AddPeakMhz);
        vm.AddPeakMhz = "9999";
        vm.AddPeakCommand.Execute(null);
        Assert.Contains("outside the scans", vm.ChoiceError);
        Assert.Equal(suggested + 2, vm.PeakChoices.Count);
        Assert.Equal(vm.PeakChoices.OrderBy(c => c.Hz).Select(c => c.Hz), vm.PeakChoices.Select(c => c.Hz)); // in frequency order

        var ticked = vm.PeakChoices.Count(c => c.Ticked);
        var tickedH = vm.PeakChoices.Count(c => c.Ticked && c.Polarization == "H");
        vm.MeasureChosenCommand.Execute(null);
        Assert.False(vm.IsChoosingPeaks);

        // after those finals the run asks one more time, for every scan: the unmarked suggestion is still offered, and the measured ones are shown in grey
        await WaitChoosing(vm);
        Assert.Contains("Measure more", vm.ChoiceTitle);
        Assert.Equal(ticked, vm.PeakChoices.Count(c => c.Source == "measured"));
        Assert.All(vm.PeakChoices.Where(c => c.Source == "measured"), c => { Assert.False(c.CanTick); c.Ticked = true; Assert.False(c.Ticked); });
        Assert.Equal("Continue", vm.ChoiceNoneLabel);
        Assert.Single(vm.PeakChoices, c => c.Source == "suggested" && !c.Ticked);
        vm.MeasureNoneCommand.Execute(null); // nothing more: the run completes
        await running;

        Assert.Equal("complete", vm.LastRun!.Outcome);
        Assert.Empty(vm.PeakChoices);
        var first = vm.LastRun.Scans[0];
        Assert.StartsWith("the operator:", first.PeaksChosenBy);
        Assert.Contains("1 added", first.PeaksChosenBy);
        Assert.Equal(tickedH, first.Peaks.Count);
        Assert.True(vm.IsIdle);
    }

    [Fact]
    public async Task A_click_in_the_other_band_puts_the_cursor_there_not_on_the_band_edge_and_H_V_stay_locked_during_the_run()
    {
        // the review of 2026-10-22: with every band on one axis, a click at 5 GHz with the cursor in 1–3.6 GHz went to 3.6 GHz
        var path = Path.Combine(_data.Templates, "Two bands.emissions.json");
        var t = new EmissionsTemplate { Name = "Two bands", Standard = "FCC 15 Class B" };
        foreach (var (name, lo, hi) in new[] { ("30-500", 30e6, 500e6), ("500-1000", 500e6, 1e9) })
            t.Bands.Add(new EmissionsBand
            {
                Name = name, StartHz = lo, StopHz = hi, RbwHz = 120e3, StepHz = 60e3, DwellS = 0.001, AttenuationDb = 10,
                AntennaFactor = "AF", Factors = { "Cable", "Preamp" }, ScanLimitName = "Class B",
                Finals = { new EmissionsFinal { Detector = EmissionsDetector.QuasiPeak, LimitName = "Class B", DwellS = 1 } }
            });
        JsonStore.Save(path, t);
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.Single(c => c.Path == path);
        vm.PromptInRehearsal = true;
        vm.PromptPosition = _ => true;
        vm.PeakSelection = EmissionsViewModel.SelectManual;
        Assert.True(vm.CanTurnAntenna);

        var running = vm.RunAsync();
        await WaitChoosing(vm);
        Assert.False(vm.CanTurnAntenna); // the pauses of a run included: only the mast and turntable are necessary to maximise
        await vm.PolarizeAsync("V");     // and a request has no effect
        vm.PlaceCursor(200e6);
        Assert.InRange(vm.CursorHz, 199.9e6, 200.1e6);
        vm.PlaceCursor(800e6);           // the other band
        Assert.InRange(vm.CursorHz, 799.9e6, 800.1e6);
        vm.PlaceCursor(300e6);           // and back
        Assert.InRange(vm.CursorHz, 299.9e6, 300.1e6);
        vm.StopCommand.Execute(null);
        await running;
        Assert.True(vm.CanTurnAntenna);
    }

    [Fact]
    public async Task H_V_work_at_a_runs_own_turn_the_antenna_pauses_not_at_a_maximise_pause_and_a_wrong_antenna_keeps_the_pause_open()
    {
        var vm = NewVm();
        vm.PromptInRehearsal = true;
        vm.PeakSelection = EmissionsViewModel.SelectAutomatic;
        var running = vm.RunAsync();

        // the run's own "set the position" pause asks for the antenna: H / V work there (a run without a positioner)
        await WaitPaused(vm);
        Assert.Equal("Scan", vm.PauseButton);
        Assert.True(vm.CanTurnAntenna);
        // the antenna stays in the other polarisation: Scan keeps the pause open and says so (the fixes of the review of 2026-10-22)
        vm.PositionerTwin.Sc99v.Tower.Polarization = "V";
        vm.PauseContinueCommand.Execute(null);
        for (var i = 0; i < 100 && !(vm.IsPaused && vm.PauseTitle.StartsWith("The antenna reads V, not H")); i++) await Task.Delay(20);
        Assert.StartsWith("The antenna reads V, not H", vm.PauseTitle);
        vm.PositionerTwin.Sc99v.Tower.Polarization = "H";
        vm.PauseContinueCommand.Execute(null);

        // then to the first maximise pause: the mast and turntable are permitted to move, the antenna is not
        while (vm.IsRunning && !(vm.IsPaused && vm.PauseButton == "Measure"))
        {
            if (vm.IsPaused && vm.PauseButton != "Measure") vm.PauseContinueCommand.Execute(null);
            await Task.Delay(20);
        }
        Assert.True(vm.IsMaximisePause);
        Assert.True(vm.CanMovePositioner);
        Assert.False(vm.CanTurnAntenna);
        // the run still polls the positioner through this pause: count a copy, never the live log
        var before = vm.PositionerTwin.GetInstrument("sc99v-tower").CommandsSoFar().Count(c => c is "PV" or "PH");
        await vm.PolarizeAsync(vm.PositionerTwin.Sc99v.Tower.Polarization == "H" ? "V" : "H");
        Assert.Equal(before, vm.PositionerTwin.GetInstrument("sc99v-tower").CommandsSoFar().Count(c => c is "PV" or "PH"));
        vm.StopCommand.Execute(null);
        await running;
    }

    [Fact]
    public async Task Manual_mode_ticks_nothing_and_Automatic_mode_and_a_rehearsal_without_prompts_never_pause()
    {
        var vm = NewVm();
        vm.PromptInRehearsal = true;
        vm.PromptPosition = _ => true;
        vm.PeakSelection = EmissionsViewModel.SelectManual;
        var running = vm.RunAsync();
        await WaitChoosing(vm);
        Assert.All(vm.PeakChoices, c => Assert.False(c.Ticked));
        vm.StopCommand.Execute(null); // a stop during the selection stops the run immediately
        await running;
        Assert.Equal("aborted", vm.LastRun!.Outcome);
        Assert.Contains("choosing the final points", vm.LastRun.OutcomeDetail);
        Assert.False(vm.IsChoosingPeaks);

        vm.PeakSelection = EmissionsViewModel.SelectAutomatic;
        await vm.RunAsync();
        Assert.Equal("complete", vm.LastRun!.Outcome);
        Assert.All(vm.LastRun.Scans, s => Assert.Equal("automatic", s.PeaksChosenBy));

        // Manual again, but a rehearsal without prompts: still automatic; and the old "Review" setting loads as Manual
        vm.PeakSelection = EmissionsViewModel.SelectManual;
        vm.PromptInRehearsal = false;
        await vm.RunAsync();
        Assert.Equal("complete", vm.LastRun!.Outcome);
        Assert.All(vm.LastRun.Scans, s => Assert.Equal("automatic", s.PeaksChosenBy));
        Assert.Equal(EmissionsViewModel.SelectManual, new EmissionsViewModel(_data, AppSettings.Load(_data), new AuditLog(_data)).PeakSelection);
        var old = AppSettings.Load(_data);
        old.EmiPeakSelection = EmissionsViewModel.SelectReview;
        Assert.Equal(EmissionsViewModel.SelectManual, new EmissionsViewModel(_data, old, new AuditLog(_data)).PeakSelection);
    }

    [Fact]
    public void A_template_naming_a_signal_path_shows_the_paths_calibration_and_equipment_and_the_editor_offers_the_paths()
    {
        JsonStore.Save(_data.EquipmentRegisterFile, new EquipmentRegister
        {
            Instruments = { new EquipmentItem { Serial = "RE002", Model = "Storm cable 3 m" }, new EquipmentItem { Serial = "SN1", Model = "ACL-6000", RequiresCalibration = true, CalibrationDue = new(2030, 1, 1) } },
            Paths =
            {
                new SignalPath { Name = "3 m chamber · cable", Kind = EmissionsFactorKind.CableLoss, Instruments = { "RE002" },
                    Calibrations = { new PathCalibration { Id = "CL-1", MeasuredOn = new(2026, 6, 23), ValidUntil = new(2030, 6, 23), Table = "Cable" } } },
                new SignalPath { Name = "3 m chamber · antenna", Kind = EmissionsFactorKind.AntennaFactor, Instruments = { "SN1" },
                    Calibrations = { new PathCalibration { Id = "AF-1", MeasuredOn = new(2026, 8, 27), ValidUntil = new(2030, 8, 27), Method = PathCalibration.External, Table = "AF" } } },
            }
        });
        var path = Path.Combine(_data.Templates, "paths.emissions.json");
        var t = JsonStore.Load<EmissionsTemplate>(Path.Combine(_data.Templates, CaffeinatedDataLayout.SafeFile("Lab 3 m") + ".emissions.json"));
        (t.Id, t.Name, t.Bands[0].AntennaFactor, t.Bands[0].Factors) = (Guid.NewGuid().ToString("n"), "Paths", "3 m chamber · antenna", new() { "3 m chamber · cable", "Preamp" });
        JsonStore.Save(path, t);

        var vm = NewVm();
        Assert.Contains("equipment register: 2 signal path(s)", vm.StoreSummary);
        vm.SelectedTemplate = vm.Templates.Single(c => c.Path == path);
        Assert.True(vm.Plan!.Ok, string.Join("; ", vm.Plan.Problems));
        var cable = Assert.Single(vm.Tables, r => r.Name == "3 m chamber · cable");
        Assert.True(cable.Found);
        Assert.Contains("signal path · calibration 2026-06-23, valid to 2030-06-23", cable.Status);
        Assert.Contains("Storm cable 3 m s/n RE002", cable.Status);
        Assert.Equal("cable loss (dB, added)", cable.Use);
        Assert.Contains(vm.PlanWarnings, w => w.Contains("'Preamp' is a table named directly"));

        var editor = new EmissionsTemplateEditorViewModel(t, vm.Factors, vm.Limits, null, vm.Equipment);
        Assert.Equal("3 m chamber · antenna", editor.AntennaFactorNames[0]);
        Assert.Contains("AF", editor.AntennaFactorNames);
        Assert.Equal("3 m chamber · cable", editor.OtherFactorNames[0]);
        Assert.Contains("Cable", editor.OtherFactorNames);
    }

    [Fact]
    public async Task A_note_from_the_Records_tab_amends_the_record_and_Report_then_opens_the_amendment()
    {
        var vm = NewVm();
        await vm.RunAsync();
        var row = Assert.Single(vm.Records);
        Assert.EndsWith("report.html", row.ReportPath);

        vm.AskNote = () => null;
        vm.AddNoteCommand.Execute(row);
        Assert.False(File.Exists(Path.Combine(row.Folder, "notes.log")));

        vm.AskNote = () => "rehearsal for operator training";
        vm.AddNoteCommand.Execute(row);
        Assert.EndsWith("report-amendment-01.html", row.ReportPath);
        Assert.Contains("rehearsal for operator training", File.ReadAllText(row.ReportPath));
        Assert.True(SessionIntegrity.Verify(row.Folder, new AuditLog(_data)).Ok);
    }

    [Fact]
    public void Editing_a_lab_template_saves_it_in_place_and_a_rename_leaves_one_file_both_changes_logged()
    {
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.Single(t => t.Template.Name == "Lab 3 m");
        var oldPath = vm.SelectedTemplate.Path;
        var id = vm.SelectedTemplate.Template.Id;

        vm.AskEditTemplate = editor => { editor.Bands[0].StepKhz = "40"; return editor.Edited(); };
        vm.EditTemplateCommand.Execute(null);
        Assert.Equal(oldPath, vm.SelectedTemplate!.Path);
        Assert.Equal(40e3, vm.SelectedTemplate.Template.Bands[0].StepHz, 6);
        Assert.Contains(new AuditLog(_data).Read(), e => e.Action == "emissions-template.saved" && e.Subject == "Lab 3 m");

        vm.AskEditTemplate = editor => { editor.Name = "Lab 3 m chamber"; return editor.Edited(); };
        vm.EditTemplateCommand.Execute(null);
        Assert.Equal("Lab 3 m chamber", vm.SelectedTemplate!.Template.Name);
        Assert.Equal(id, vm.SelectedTemplate.Template.Id);
        Assert.False(File.Exists(oldPath));
        Assert.Single(vm.Templates, t => !t.IsExample);
        Assert.Contains(new AuditLog(_data).Read(), e => e.Action == "emissions-template.deleted" && e.Detail.Contains("renamed to"));
    }

    [Fact]
    public void Cancelling_the_editor_changes_nothing_and_New_starts_a_runnable_shape_once_the_tables_are_named()
    {
        var vm = NewVm();
        var file = vm.SelectedTemplate!.Path;
        var before = File.ReadAllText(file);
        vm.AskEditTemplate = editor => { editor.Name = "changed"; return null; };
        vm.EditTemplateCommand.Execute(null);
        Assert.Equal(before, File.ReadAllText(file));
        Assert.Equal("Lab 3 m", vm.SelectedTemplate!.Template.Name);

        EmissionsTemplateEditorViewModel? seen = null;
        vm.AskEditTemplate = editor =>
        {
            seen = editor;
            var b = editor.Bands.Single();
            b.AntennaFactor = "AF";
            b.FactorToAdd = "Cable"; b.AddFactorCommand.Execute(null);
            b.FactorToAdd = "Preamp"; b.AddFactorCommand.Execute(null);
            b.ScanLimit = "Class B";
            b.Finals.Single().LimitName = "Class B";
            return editor.Edited();
        };
        vm.NewTemplateCommand.Execute(null);
        Assert.Equal("New emissions test", vm.SelectedTemplate!.Template.Name);
        Assert.True(vm.Plan!.Ok, string.Join("; ", vm.Plan.Problems));
        Assert.Contains("Ready to run", seen!.Verdict);
        Assert.True(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_report_with_chosen_sections_is_written_beside_the_records_with_the_charts_as_PNG_when_asked()
    {
        var vm = NewVm();
        vm.OpenReports = false;
        vm.SelectedTemplate!.Template.ReportTemplates.Add("Results"); // the report of the test template, written at close
        await vm.RunAsync();
        Assert.Equal("complete", vm.LastRun!.Outcome);
        var record = vm.LastRecord;
        var atClose = Path.Combine(EmissionsReportWriter.DefaultFolder(_data, record), "Results", "report.html");
        Assert.True(File.Exists(atClose), atClose);
        Assert.DoesNotContain("Tables used", File.ReadAllText(atClose));
        Assert.Contains(vm.LogLines, l => l.Contains("report 'Results' written"));

        var rendered = new List<(string? Band, string Path)>();
        vm.RenderChartPng = (run, bands, band, path) => { rendered.Add((band?.Name, path)); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, new byte[] { 1 }); };
        // the dialog: the Results template with PNG charts and signatures ticked for this report, and kept as those of the template
        vm.AskReportOptions = (name, folder, settings, preview) =>
        {
            Assert.Equal(Path.GetFileName(record), name);
            Assert.StartsWith(Path.Combine(_data.Root, "Reports"), folder);
            var t = ReportSettings.Find(settings.Emissions, "Results")!.Copy();
            t.Blocks = t.EffectiveBlocks();
            foreach (var b in t.Blocks.Where(b => b.Kind.StartsWith("chart"))) b.Settings["png"] = "true";
            t.Blocks.Add(ReportBlock.Of("signatures"));
            var previewed = preview.Render(t.Blocks, anchors: true);
            Assert.True(File.Exists(previewed), previewed);
            Assert.Contains("data-block='", File.ReadAllText(previewed!).Replace("data-block=\"", "data-block='"));
            Assert.Single(rendered); // the preview also drew the chart of the band as a PNG
            rendered.Clear();
            return new ReportChoice<EmissionsReportOptions>(t, PngsOnly: false, SaveToTemplate: true);
        };
        vm.ReportCommand.Execute(null);

        var report = vm.LastWrittenReport;
        Assert.True(File.Exists(report), report);
        Assert.Equal(atClose, report); // the same template: the page written at close is replaced
        var html = File.ReadAllText(report);
        Assert.Contains("<img src=\"charts/30-1000.png\"", html);
        Assert.Contains("Tested by", html);
        Assert.DoesNotContain("Tables used", html);
        Assert.Single(rendered); // one band: no chart of all bands
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(report)!, "charts", "30-1000.png")));
        // the record's own files are as they were at close
        Assert.True(File.Exists(Path.Combine(record, "report.html")));
        Assert.Empty(Directory.GetFiles(record, "*.png", SearchOption.AllDirectories));
        var kept = ReportSettings.Find(AppSettings.Load(_data).Reports.Emissions, "Results")!.Blocks;
        Assert.Contains(kept, b => b.Kind == "signatures");
        Assert.True(kept.First(b => b.Kind == "chart-band").Is("png"));
        Assert.Contains(vm.LogLines, l => l.Contains("report 'Results' written"));

        // PNGs only: the images, no page
        rendered.Clear();
        vm.AskReportOptions = (_, _, settings, _) => new ReportChoice<EmissionsReportOptions>(ReportSettings.Find(settings.Emissions, "Full report")!, PngsOnly: true, SaveToTemplate: false);
        vm.ReportRecordCommand.Execute(vm.Records.First(r => r.Folder == record));
        Assert.EndsWith("charts", vm.LastWrittenReport);
        Assert.Single(rendered);
        // cancelled: nothing is written
        var before = Directory.GetFiles(EmissionsReportWriter.DefaultFolder(_data, record), "*", SearchOption.AllDirectories).Length;
        vm.AskReportOptions = (_, _, _, _) => null;
        vm.ReportCommand.Execute(null);
        Assert.Equal(before, Directory.GetFiles(EmissionsReportWriter.DefaultFolder(_data, record), "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void The_picker_describes_each_template_in_chips_and_Duplicate_saves_a_copy_of_the_lab_template()
    {
        Template("Lab 3 m", "Cable");
        var vm = NewVm();
        var lab = vm.Templates.Single(t => t.Name == "Lab 3 m");
        vm.SelectedTemplate = lab;
        Assert.Equal("lab", lab.Kind);
        Assert.Contains("FCC 15 Class B · 1 band, 30 MHz–1 GHz · antenna set manually", lab.Subtitle);
        Assert.Equal("example", vm.Templates.First(t => t.IsExample).Kind);
        // the chips: ready first, then what the template does
        Assert.StartsWith("✔ ready", vm.TemplateChips[0].Text);
        Assert.Equal("warn", vm.TemplateChips[0].Tone); // ready, with the warnings of the plan (no uncertainty given, the range) counted in the chip
        Assert.Contains(vm.TemplateChips, c => c.Text == "H + V");
        Assert.Contains(vm.TemplateChips, c => c.Text == "30 MHz–1 GHz · stepped, 1 ms" && c.Tone == "accent");
        Assert.Contains(vm.TemplateChips, c => c.Text == "finals: quasi-peak");
        Assert.Contains(vm.TemplateChips, c => c.Text == "antenna set manually at each prompt");
        // a template with a table missing says so first, in red
        var missing = vm.Templates.First(t => t.IsExample);
        vm.SelectedTemplate = missing;
        Assert.StartsWith("✖", vm.TemplateChips[0].Text);
        Assert.Equal("crit", vm.TemplateChips[0].Tone);
        Assert.Contains(vm.TemplateChips, c => c.Text.Contains("analyzer, 5 sweeps"));
        Assert.Contains(vm.TemplateChips, c => c.Text.StartsWith("continuous movement:"));

        // Duplicate: a copy of the lab's own template in the editor, saved with a new name; the source stays
        vm.SelectedTemplate = lab;
        vm.AskEditTemplate = editor => { Assert.Equal("Lab 3 m (copy)", editor.Name); Assert.Contains("a copy", editor.Context); return editor.Edited(); };
        Assert.True(vm.DuplicateTemplateCommand.CanExecute(null));
        vm.DuplicateTemplateCommand.Execute(null);
        Assert.Equal("Lab 3 m (copy)", vm.SelectedTemplate!.Name);
        Assert.False(vm.SelectedTemplate.IsExample);
        Assert.Contains(vm.Templates, t => t.Name == "Lab 3 m" && !t.IsExample);
        Assert.NotEqual(lab.Template.Id, vm.SelectedTemplate.Template.Id);
    }

    [Fact]
    public async Task A_rehearsal_never_asks_about_the_receivers_alignment()
    {
        // the lab's list of 2026-10-23, item 5: the question is for a real receiver; the twin has nothing to align
        var vm = NewVm();
        vm.Choose = (_, _, _) => throw new Xunit.Sdk.XunitException("a rehearsal was asked about the receiver's alignment");
        vm.SelectedTemplate = vm.Templates.First(t => t.Template.Name == "Lab 3 m");
        await vm.RunAsync();
        Assert.Equal("FAIL", vm.LastRun!.Verdict);
        Assert.DoesNotContain(vm.LogLines, l => l.Contains("alignment"));
    }

    [Fact]
    public void Each_limit_line_takes_its_colour_and_label_from_Settings_else_the_palette_and_its_file_name()
    {
        // the lab's list of 2026-10-23, item 2: "change limit line colors (per limit in settings) + descriptions or file name"
        JsonStore.Save(Path.Combine(_data.Tables, "Class B AV.limit.json"), new LimitLine
        {
            Name = "Class B AV", Source = new TableSource("TDK", @"D:\TDK Factors and Limits\FCC15B-3m-AV.lim", "", DateTimeOffset.Now),
            Points = { new(30e6, 30), new(1e9, 30) }
        });
        var t = new EmissionsTemplate
        {
            Name = "Two lines", Standard = "FCC 15 Class B",
            Bands =
            {
                new EmissionsBand
                {
                    Name = "30-1000", StartHz = 30e6, StopHz = 1e9, RbwHz = 120e3, StepHz = 60e3, AntennaFactor = "AF", Factors = { "Cable", "Preamp" }, ScanLimitName = "Class B",
                    Finals =
                    {
                        new EmissionsFinal { Detector = EmissionsDetector.QuasiPeak, LimitName = "Class B", DwellS = 1 },
                        new EmissionsFinal { Detector = EmissionsDetector.CisprAverage, LimitName = "Class B AV", DwellS = 1 },
                    }
                }
            }
        };
        JsonStore.Save(Path.Combine(_data.Templates, "two-lines.emissions.json"), t);

        // nothing in Settings: the palette in the order in which the template gives its lines, and the file name if the line has one
        var plain = NewVm();
        plain.SelectedTemplate = plain.Templates.First(x => x.Template.Name == "Two lines");
        Assert.Equal(2, plain.ChartLimits.Count);
        var scan = Assert.Single(plain.ChartLimits, l => l.IsScanLimit);
        Assert.Equal("Class B", scan.Label); // no source file on the line of the fixture: its name
        Assert.Equal(EmissionsLimitStyles.Palette[0], scan.Colour);
        var av = Assert.Single(plain.ChartLimits, l => !l.IsScanLimit);
        Assert.Equal("FCC15B-3m-AV", av.Label); // the TDK file it came from, without its extension
        Assert.Equal(EmissionsLimitStyles.Palette[1], av.Colour);

        // Settings → Emissions: the colour and label for each line have priority, and stay after a save and a load
        var settings = new AppSettings { EmiLimitStyles = { new EmiLimitStyle { Name = "class b", Colour = "Violet", Label = "FCC 15 B 3 m" }, new EmiLimitStyle { Name = "Class B AV", Colour = "#2AB3A6" } } };
        settings.Save(_data);
        var styled = new EmissionsViewModel(_data, AppSettings.Load(_data), new AuditLog(_data));
        styled.SelectedTemplate = styled.Templates.First(x => x.Template.Name == "Two lines");
        Assert.Equal(("FCC 15 B 3 m", "Violet"), styled.ChartLimits.Single(l => l.IsScanLimit) is { } s ? (s.Label, s.Colour) : default);
        Assert.Equal(("FCC15B-3m-AV", "#2AB3A6"), styled.ChartLimits.Single(l => !l.IsScanLimit) is { } a ? (a.Label, a.Colour) : default);

        // the rows of the Settings tab: the lines of CaffeinatedData with their styles, and a row keeps only what it says
        var row = new EmiLimitStyleRow("Class B AV", @"D:\TDK Factors and Limits\FCC15B-3m-AV.lim", "", "");
        Assert.False(row.IsSet);
        Assert.Equal("FCC15B-3m-AV", row.Fallback);
        row.Colour = " Teal ";
        Assert.True(row.IsSet);
        Assert.Equal(("Class B AV", "Teal", ""), (row.ToSetting().Name, row.ToSetting().Colour, row.ToSetting().Label));
    }
}
