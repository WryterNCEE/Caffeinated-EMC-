using System.ComponentModel;

namespace Caffeinated.App;

/// <summary>
/// The test that is live on the radiated side (a run, survey, linearity check or calibration), for the station
/// bar that the windows share. The row has the test, its progress, the operator who runs it and the station.
/// The operator sees the row from each of the windows. Thus the operator never has to change windows to learn
/// what the radiated side does.
/// </summary>
public sealed class LiveTestsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private RunViewModel Run => _main.Run;
    private CalibrateViewModel Calibrate => _main.Calibrate;

    public LiveTestsViewModel(MainViewModel main)
    {
        _main = main;
        PropertyChangedEventHandler refresh = (_, e) =>
        {
            if (e.PropertyName is nameof(RunViewModel.IsRunning) or nameof(RunViewModel.CurrentMhz)
                or nameof(RunViewModel.Outcome) or nameof(RunViewModel.ProgressFraction)
                or nameof(RunViewModel.RunningName) or nameof(RunViewModel.Operator)
                or nameof(CalibrateViewModel.IsRunning) or nameof(MainViewModel.StationId))
                RaiseRf();
        };
        main.Run.PropertyChanged += refresh;
        main.Calibrate.PropertyChanged += refresh;
        main.PropertyChanged += refresh;
    }

    // ---- radiated ----

    public bool RfLive => Run.IsRunning || Calibrate.IsRunning;

    /// <summary>"run" while RF can be on, "idle" at all other times.</summary>
    public string RfState => RfLive ? "run" : "idle";

    public string RfTest =>
        Run.IsRunning ? Run.RunningName
        : Calibrate.IsRunning ? "Field calibration"
        : Run.Outcome is "idle" or "" ? "idle" : $"idle · last: {Run.Outcome}";

    public double RfFraction => Run.IsRunning ? Run.ProgressFraction : 0;

    public string RfProgress =>
        Run.IsRunning ? $"{RfFraction * 100:0} % · {Run.CurrentMhz} MHz"
        : Calibrate.IsRunning ? "calibrating" : "";

    public string RfWho => RfLive ? $"{_main.StationId} · {Run.OperatorName}" : "";

    /// <summary>An idle side uses no space in the bar. A side that is running, or that the operator must look at, uses space.</summary>
    public bool RfShown => RfState != "idle";

    private void RaiseRf()
    {
        foreach (var p in new[] { nameof(RfLive), nameof(RfState), nameof(RfShown), nameof(RfTest), nameof(RfFraction), nameof(RfProgress), nameof(RfWho) })
            Raise(p);
    }
}
