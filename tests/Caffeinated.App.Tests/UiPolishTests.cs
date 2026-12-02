using System.IO;
using System.Windows;
using Caffeinated.App;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>
/// Roadmap A-5: the window opens on a screen, a save says so beside the button and not in a
/// dialog, the optional roles of a setup can be set back to "(none)", and the Guide card folds away on
/// the editor tabs.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class UiPolishTests : IDisposable
{
    private static readonly Rect OneScreen = new(0, 0, 1920, 1080);
    private static readonly Rect OneWorkArea = new(0, 0, 1920, 1040);
    private static readonly Size Default = new(1280, 780);
    private static readonly Size Min = new(720, 480);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-app-a5-" + Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        Dialogs.Handler = null;
        Caffeinated.Drivers.TransportTrace.Current?.Dispose();
        Caffeinated.Drivers.TransportTrace.Current = null;
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void A_first_start_is_centred_and_never_larger_than_a_small_laptop_screen()
    {
        var laptop = new Rect(0, 0, 1366, 728);
        var p = WindowPlacement.Fit(null, new Rect(0, 0, 1366, 768), laptop, Default, Min);
        Assert.Equal(1280, p.Width);
        Assert.Equal(728, p.Height);                  // with 780 the window goes below the taskbar
        Assert.Equal((1366 - 1280) / 2.0, p.Left);
        Assert.Equal(0, p.Top);
        Assert.False(p.Maximized);
    }

    [Fact]
    public void A_saved_place_is_kept_while_it_is_on_a_screen_and_brought_back_when_it_is_not()
    {
        var kept = WindowPlacement.Fit(new WindowPlacement(100, 50, 1400, 900, true), OneScreen, OneWorkArea, Default, Min);
        Assert.Equal(new WindowPlacement(100, 50, 1400, 900, true), kept);

        // the second monitor that it was on is gone
        var lost = WindowPlacement.Fit(new WindowPlacement(2500, 100, 1200, 800, false), OneScreen, OneWorkArea, Default, Min);
        Assert.Equal((1920 - 1200) / 2.0, lost.Left);
        Assert.Equal((1040 - 800) / 2.0, lost.Top);

        // only a thin strip shows: brought back
        var sliver = WindowPlacement.Fit(new WindowPlacement(1850, 100, 1200, 800, false), OneScreen, OneWorkArea, Default, Min);
        Assert.True(sliver.Left + sliver.Width <= 1920);

        // the title bar is above the top edge: moved down to it
        var high = WindowPlacement.Fit(new WindowPlacement(200, -300, 1200, 800, false), OneScreen, OneWorkArea, Default, Min);
        Assert.Equal(0, high.Top);

        // larger than all screens together, or not valid: made to fit
        var huge = WindowPlacement.Fit(new WindowPlacement(0, 0, 5000, 3000, false), OneScreen, OneWorkArea, Default, Min);
        Assert.Equal(1920, huge.Width);
        Assert.Equal(1080, huge.Height);
        var junk = WindowPlacement.Fit(new WindowPlacement(double.NaN, 0, 0, 0, false), OneScreen, OneWorkArea, Default, Min);
        Assert.Equal(Default.Width, junk.Width);
    }

    [Fact]
    public void The_placement_survives_the_settings_file()
    {
        var data = new CaffeinatedDataLayout(_root);
        var settings = new AppSettings { Window = new WindowPlacement(-1600, 20, 1500, 950, true) };
        settings.Save(data);
        Assert.Equal(settings.Window, AppSettings.Load(data).Window);
    }

    [Fact]
    public void A_save_is_refused_while_a_number_box_holds_text_that_is_not_a_number()
    {
        var data = new CaffeinatedDataLayout(_root);
        SampleData.Seed(data, new AuditLog(data));
        var vm = new MainViewModel(data, new AppSettings());
        var dialogs = new List<string>();
        Dialogs.Handler = (text, caption, _) => { dialogs.Add(caption); return MessageBoxResult.OK; };
        var template = vm.Templates.First();
        var saved = template.TargetValue;
        vm.TemplatesTab.Selected = template;

        // "3,5" typed for the level: the box has a red outline, and the working copy has the 3 that came before the comma
        vm.TemplatesTab.Edit!.TargetValue = 3;
        vm.HasEntryErrors = tab => ReferenceEquals(tab, vm.TemplatesTab);   // the window is asked about THIS form
        vm.TemplatesTab.SaveCommand.Execute(null);

        Assert.Equal("Caffeinated EMC — Not saved", Assert.Single(dialogs));
        Assert.Equal(saved, template.TargetValue);                 // nothing was written that a person did not type
        Assert.False(vm.TemplatesTab.HasSaveNote);

        // corrected, it saves
        vm.TemplatesTab.Edit.TargetValue = 3.5;
        vm.HasEntryErrors = _ => false;
        vm.TemplatesTab.SaveCommand.Execute(null);
        Assert.Equal(3.5, template.TargetValue);

        // and a red box on the template form does not prevent the save of a device
        vm.HasEntryErrors = tab => ReferenceEquals(tab, vm.TemplatesTab);
        dialogs.Clear();
        vm.DevicesTab.Selected = vm.Devices.First();
        vm.DevicesTab.SaveCommand.Execute(null);
        Assert.Empty(dialogs);
        Assert.True(vm.DevicesTab.HasSaveNote);
    }

    [Fact]
    public void A_save_is_said_beside_the_button_not_in_a_dialog_and_the_next_edit_clears_it()
    {
        var data = new CaffeinatedDataLayout(_root);
        SampleData.Seed(data, new AuditLog(data));
        var vm = new MainViewModel(data, new AppSettings());
        var dialogs = new List<string>();
        Dialogs.Handler = (text, caption, _) => { dialogs.Add(caption); return MessageBoxResult.OK; };

        vm.DevicesTab.Selected = vm.Devices.First();
        vm.DevicesTab.SaveCommand.Execute(null);

        Assert.Empty(dialogs);
        Assert.StartsWith("✓ Saved '", vm.DevicesTab.SaveNote);
        Assert.True(vm.DevicesTab.HasSaveNote);

        vm.DevicesTab.Edit!.Name += " (edited)";
        vm.DevicesTab.RefreshDirty();
        Assert.True(vm.DevicesTab.IsDirty);
        Assert.False(vm.DevicesTab.HasSaveNote);
    }

    [Fact]
    public void A_setups_probe_amplifier_and_switch_unit_can_be_set_back_to_none()
    {
        var data = new CaffeinatedDataLayout(_root);
        SampleData.Seed(data, new AuditLog(data));
        var vm = new MainViewModel(data, new AppSettings());
        vm.SetupsTab.Selected = vm.Setups.First();
        var edit = vm.SetupsTab.Edit!;

        Assert.Equal("", edit.Probes.First().Id);
        Assert.StartsWith("(none", edit.Probes.First().Name);
        Assert.StartsWith("(none", edit.Amplifiers.First().Name);
        Assert.StartsWith("(none", edit.SwitchUnits.First().Name);
        Assert.NotEqual("", edit.FieldProbeProfileId);

        edit.FieldProbeProfileId = "";
        edit.AmplifierProfileId = "";
        Assert.Equal("", edit.FieldProbeProfileId);             // the box shows "(none)"
        vm.SetupsTab.SaveCommand.Execute(null);
        var saved = LabStore.Load(data).Setups.Single();
        Assert.Null(saved.FieldProbeProfileId);                 // stored as unbound, not as ""
        Assert.Null(saved.Elements.First(e => e.Role == PathRole.Amplifier).DeviceProfileId);
    }

    [Fact]
    public void The_guide_folds_its_steps_on_the_editor_tabs_and_opens_them_on_request()
    {
        var data = new CaffeinatedDataLayout(_root);
        var vm = new MainViewModel(data, new AppSettings());
        Assert.True(vm.Guide.ShowSteps);

        vm.Guide.OnEditorTab = true;
        Assert.False(vm.Guide.ShowSteps);
        vm.Guide.ToggleStepsCommand.Execute(null);
        Assert.True(vm.Guide.ShowSteps);

        vm.Guide.OnEditorTab = false;
        vm.Guide.OnEditorTab = true;                             // a new visit starts folded again
        Assert.False(vm.Guide.ShowSteps);
    }

    // A-6: before, a Stop then a Start let the exit of the old worker stop the new one
    [Fact]
    public async Task A_preview_stopped_and_started_again_keeps_running_and_releases_the_camera_when_stopped()
    {
        var data = new CaffeinatedDataLayout(_root);
        var vm = new MainViewModel(data, new AppSettings());
        var rehearse = vm.Rehearse;
        Assert.Equal("demo", rehearse.Camera);
        Assert.True(rehearse.WaitForCameraRelease(TimeSpan.Zero));        // no preview: nothing to wait for

        rehearse.StartCommand.Execute(null);
        await Task.Delay(150);
        rehearse.Stop();
        Assert.False(rehearse.CaptureAlive);
        rehearse.StartCommand.Execute(null);
        await Task.Delay(600);                                              // the first worker stopped a long time before
        Assert.True(rehearse.IsRunning);
        Assert.True(rehearse.CaptureAlive);
        Assert.False(rehearse.WaitForCameraRelease(TimeSpan.FromMilliseconds(50)));

        rehearse.Stop();
        Assert.False(rehearse.CaptureAlive);
        Assert.True(rehearse.WaitForCameraRelease(TimeSpan.FromSeconds(1)));
    }
}
