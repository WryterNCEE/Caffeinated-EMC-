using System.IO;
using Caffeinated.App;
using Caffeinated.Data;
using Caffeinated.Drivers.Sunol;

namespace Caffeinated.App.Tests;

/// <summary>
/// The lab's list of 2026-10-23, item 14, the screen side: the Speed boxes of the Positioner tab are the station's own speed
/// for each axis, kept on this PC. The jog moves at that speed. The positioner of a run gives each mover the speed of the
/// template, or, if there is none, the speed of the station. On the twins.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class EmissionsPositionerSpeedTests : IDisposable
{
    private readonly string _temp;
    private readonly CaffeinatedDataLayout _data;

    public EmissionsPositionerSpeedTests() => _data = EmissionsTestData.Make("caffeinated-app-speed-", out _temp);

    public void Dispose()
    {
        try { if (Directory.Exists(_temp)) Directory.Delete(_temp, true); } catch (IOException) { }
    }

    [Fact]
    public async Task The_tabs_speed_boxes_are_the_stations_setting_the_jog_moves_at_it_and_a_templates_own_wins_in_a_run()
    {
        var slowMast = EmissionsTestData.TemplateWithPositions(_data, "Slow mast", new[] { 1.0, 2 }, new[] { 0.0, 180 }, mastSpeed: 0);
        var vm = new EmissionsViewModel(_data, new AppSettings(), new AuditLog(_data));
        vm.PositionerTwin.Sc99v.TimeScale = 50; // the mast of the twin moves fast: the test does not wait for it
        vm.SelectedTemplate = vm.Templates.Single(c => c.Template.Name == "Lab 3 m");
        Assert.Equal(("", ""), (vm.MastSpeed, vm.TurntableSpeed));
        Assert.Null(vm.SpeedFor(Sc99vAxis.Tower));

        // the boxes: the program keeps a speed on this PC and does not keep other input
        vm.MastSpeed = "2";
        vm.TurntableSpeed = "x";
        Assert.Equal(2, AppSettings.Load(_data).EmiMastSpeed);
        Assert.Null(AppSettings.Load(_data).EmiTurntableSpeed);
        Assert.Equal(2, vm.SpeedFor(Sc99vAxis.Tower));
        Assert.Null(vm.SpeedFor(Sc99vAxis.Turntable));
        vm.TurntableSpeed = "7";
        Assert.Null(AppSettings.Load(_data).EmiTurntableSpeed);
        vm.TurntableSpeed = "1";
        Assert.Equal(1, AppSettings.Load(_data).EmiTurntableSpeed);
        Assert.Equal(1, vm.SpeedFor(Sc99vAxis.Turntable));

        // the jog moves at that speed: SP 2 is written (and read back) before the GOTO
        await vm.NudgeAsync("up");
        Assert.False(vm.MotionFailed, vm.MotionText);
        var tower = vm.PositionerTwin.GetInstrument("sc99v-tower").CommandLog.ToList();
        var firstGoto = tower.FindIndex(c => c.StartsWith("GOTO", StringComparison.Ordinal));
        Assert.True(firstGoto > 0, string.Join(" | ", tower));
        Assert.Contains("SP 2", tower.Take(firstGoto));
        // and the controller's own speed is put back after the jog is complete (the third desk pass, 2026-10-27)
        Assert.Contains("SP 3", tower.Skip(firstGoto));
        Assert.Equal(3, vm.PositionerTwin.Sc99v.Tower.Speed);

        // the next window reads the boxes from this PC again
        var next = new EmissionsViewModel(_data, AppSettings.Load(_data), new AuditLog(_data));
        Assert.Equal(("2", "1"), (next.MastSpeed, next.TurntableSpeed));

        // a template with its own mast speed has priority while it is selected: the mast moves of a run go out at 0, the turntable moves at the 1 of the station
        vm.SelectedTemplate = vm.Templates.Single(c => c.Path == slowMast);
        Assert.Equal((0, 1), (vm.SpeedFor(Sc99vAxis.Tower), vm.SpeedFor(Sc99vAxis.Turntable)));
        vm.PromptInRehearsal = true;
        vm.PeakSelection = EmissionsViewModel.SelectAutomatic;
        vm.PromptPosition = _ => true;
        var before = tower.Count;
        await vm.RunAsync();
        Assert.Equal("complete", vm.LastRun!.Outcome);
        var during = vm.PositionerTwin.GetInstrument("sc99v-tower").CommandLog.Skip(before).ToList();
        Assert.Contains("SP 0", during);
        Assert.DoesNotContain("SP 2", during);
        Assert.Contains("SP 1", vm.PositionerTwin.GetInstrument("sc99v-turntable").CommandLog);
        Assert.Equal((3, 3), (vm.PositionerTwin.Sc99v.Tower.Speed, vm.PositionerTwin.Sc99v.Turntable.Speed)); // the speeds are put back as found
    }
}
