using System.IO;
using System.Windows;
using Caffeinated.App;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>
/// The safety behaviour of the Test Run tab, operated through its commands on the simulated bench, with
/// no window (roadmap T-3): one bus owner at a time, and RF KILL — during a run and idle — ends with
/// RF off, read back, and the level parked. <see cref="Dialogs.Handler"/> answers the dialogs.
/// The tests share that static hook and the diagnostic trace, thus they run one at a time.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class RunSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-app-run-" + Guid.NewGuid().ToString("n"));
    private readonly MainViewModel _vm;

    public RunSafetyTests()
    {
        var data = new CaffeinatedDataLayout(_root);
        SampleData.Seed(data, new AuditLog(data));
        _vm = new MainViewModel(data, new AppSettings());
        Assert.NotNull(_vm.Run.SelectedTemplate);
    }

    public void Dispose()
    {
        Dialogs.Handler = null;
        Caffeinated.Drivers.TransportTrace.Current?.Dispose();
        Caffeinated.Drivers.TransportTrace.Current = null;
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { /* a trace file that is not closed yet */ }
    }

    private static async Task Until(Func<bool> done, int seconds = 60)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("the run did not finish");
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task While_a_run_holds_the_bus_nothing_else_can_start()
    {
        bool? calibrate = null, survey = null, linearity = null, preCheck = null, again = null;
        var busy = false;
        Dialogs.Handler = (text, caption, buttons) =>
        {
            if (caption.Contains("Operator action") && calibrate is null)
            {
                busy = _vm.BusBusy;
                calibrate = _vm.Calibrate.RunCalCommand.CanExecute(null);
                survey = _vm.Run.SurveyCommand.CanExecute(null);
                linearity = _vm.Run.LinearityCommand.CanExecute(null);
                preCheck = _vm.Run.PreCheckCommand.CanExecute(null);
                again = _vm.Run.RunCommand.CanExecute(null);
            }
            return buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel ? MessageBoxResult.Yes : MessageBoxResult.OK;
        };

        _vm.Run.RunCommand.Execute(null);
        await Until(() => !_vm.Run.IsRunning);

        Assert.True(busy);
        Assert.False(calibrate);   // §8.2: one bus owner
        Assert.False(survey);
        Assert.False(linearity);
        Assert.False(preCheck);
        Assert.False(again);
        Assert.Equal("completed", _vm.Run.Outcome);
        Assert.False(_vm.BusBusy);
        Assert.False(_vm.Bench.RfOn);                             // the one bench of the app, in the state that the run gave it (T-6)
        Assert.Equal(-60, _vm.Bench.LevelDbm);
        Assert.True(_vm.Calibrate.RunCalCommand.CanExecute(null) || _vm.Calibrate.SelectedSetup is null); // free again
    }

    [Fact]
    public async Task RF_KILL_during_a_run_cancels_it_with_RF_off_read_back_and_the_level_parked()
    {
        var killed = false;
        Dialogs.Handler = (text, caption, buttons) =>
        {
            if (caption.Contains("Operator action") && !killed)
            {
                killed = true;
                _vm.Run.KillCommand.Execute(null);  // pressed while the run waits at its first prompt
            }
            return MessageBoxResult.OK;
        };

        _vm.Run.RunCommand.Execute(null);
        await Until(() => killed && !_vm.Run.IsRunning);

        var events = _vm.Run.Events.Select(e => e.Type).ToList();
        Assert.Contains("ui.rfkill", events);
        Assert.Contains("rf.off.verified", events);   // OUTP? read back as 0 (E-2)
        Assert.Contains("rf.parked", events);         // the level parked at the floor
        Assert.NotEqual("completed", _vm.Run.Outcome);
        Assert.Empty(_vm.Run.Points);                 // the kill occurred at the first prompt: the run did not key RF for a point
    }

    [Fact]
    public async Task RF_KILL_while_idle_reaches_the_generator_and_parks_it()
    {
        Dialogs.Handler = (_, _, _) => MessageBoxResult.OK;

        _vm.Run.KillCommand.Execute(null);
        await Until(() => _vm.Run.Outcome.StartsWith("RF off", StringComparison.Ordinal) || _vm.Run.Outcome.StartsWith("RF KILL:", StringComparison.Ordinal));

        Assert.StartsWith("RF off, level parked at -60 dBm", _vm.Run.Outcome);
        Assert.Contains(_vm.Run.Events, e => e.Type == "rf.off.verified");
        Assert.False(_vm.BusBusy);
        // one simulated bench for each launch (T-6): the kill parked the generator that the runs of the app use
        Assert.Equal(-60, _vm.Bench.LevelDbm);
        Assert.False(_vm.Bench.RfOn);
    }

    [Fact]
    public void Windows_ending_the_session_sends_RF_OFF_before_anything_else()
    {
        Assert.False(App.EndSessionSafely());                     // nothing is live: Windows is permitted to continue

        var order = new List<string>();
        App.EmergencyRfOff = () => order.Add("rf off");
        App.StopRunsForSessionEnd = () => order.Add("stop the runs");
        try
        {
            Assert.True(App.EndSessionSafely());                  // refused once: the run closes its record first
            Assert.Equal(new[] { "rf off", "stop the runs" }, order);

            // if a generator does not accept RF OFF, the runs are still stopped
            order.Clear();
            App.EmergencyRfOff = () => throw new TimeoutException("the connection stayed busy");
            Assert.True(App.EndSessionSafely());
            Assert.Equal(new[] { "stop the runs" }, order);
        }
        finally
        {
            App.EmergencyRfOff = null;
            App.StopRunsForSessionEnd = null;
        }
    }

    [Fact]
    public async Task A_session_end_during_a_run_leaves_RF_off_and_the_run_ended()
    {
        var asked = false;
        var refused = false;
        Dialogs.Handler = (text, caption, buttons) =>
        {
            if (caption.Contains("Operator action") && !asked)
            {
                asked = true;
                refused = App.EndSessionSafely();                 // Windows restarts for an update while the run waits here
            }
            return buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel ? MessageBoxResult.Yes : MessageBoxResult.OK;
        };

        _vm.Run.RunCommand.Execute(null);
        await Until(() => asked && !_vm.Run.IsRunning);

        Assert.True(refused);                                     // a run was live: the session end waits for it
        Assert.False(_vm.Bench.RfOn);
        Assert.NotEqual("completed", _vm.Run.Outcome);            // the connection is latched: the run did not key RF after it
        Assert.Empty(_vm.Run.Points);
        Assert.Null(App.EmergencyRfOff);                          // and the hook is released with the run
    }

    [Fact]
    public async Task A_save_during_a_run_changes_neither_the_run_nor_its_record()
    {
        var template = _vm.Run.SelectedTemplate!;
        var setup = _vm.Setups.First(s => s.Id == template.Segments[0].HardwareSetupId || s.Name == template.Segments[0].HardwareSetupId);
        var (name, dwell, reflected) = (template.Name, template.DwellSeconds, setup.ReflectedChannel);
        Assert.NotEqual(0, reflected);

        var edited = false;
        Dialogs.Handler = (text, caption, buttons) =>
        {
            if (caption.Contains("Operator action") && !edited)
            {
                // what the Save of an editor does while the run waits at its first prompt: the lab's objects
                // get the new values in place (EditBuffer.Commit) — "for the next job"
                edited = true;
                template.Name = "edited during the run";
                template.DwellSeconds = 600;       // with these values the run never completes during this test
                setup.ReflectedChannel = 0;        // and with this value the run reads no reflected power
            }
            return buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel ? MessageBoxResult.Yes : MessageBoxResult.OK;
        };

        _vm.Run.RunCommand.Execute(null);
        await Until(() => !_vm.Run.IsRunning);

        Assert.True(edited);
        Assert.Equal("completed", _vm.Run.Outcome);
        // the record says what the run used
        var record = Directory.EnumerateDirectories(_vm.Data.Results).Single();
        var snapshot = SessionSnapshotFiles.Load(Path.Combine(record, "snapshot"))!;
        Assert.Equal(name, snapshot.Template.Name);
        Assert.Equal(dwell, snapshot.Template.DwellSeconds);
        Assert.Equal(reflected, Assert.Single(snapshot.Setups).ReflectedChannel);
        var session = JsonStore.Load<Caffeinated.Core.TestSession>(Path.Combine(record, "session.json"));
        Assert.Equal(Assert.Single(snapshot.Setups).ContentHash(), session.SetupHash);
        // and the lab's objects have the edit, for the next run
        Assert.Equal("edited during the run", _vm.Run.SelectedTemplate!.Name);
        Assert.Equal(0, setup.ReflectedChannel);
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RunSafetyCollection
{
    public const string Name = "run safety (shared dialog hook)";
}
