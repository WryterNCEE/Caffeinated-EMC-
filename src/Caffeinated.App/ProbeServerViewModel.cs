using System.IO;
using System.Windows;
using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Lumiloop;

namespace Caffeinated.App;

/// <summary>
/// Operator control of the LUMILOOP TCP Server behind a tcp:// field probe: check it, start
/// it, switch the supply laser. It is on the Device List (the screen of the probe), and the
/// "Check probe" button of the Test Run tab uses it again. The laser is switched only from here,
/// after a confirmation — never by a run, a survey or a calibration.
/// </summary>
public sealed class ProbeServerViewModel : ObservableObject
{
    private readonly DeviceProfile _probe;
    private readonly Func<bool> _busBusy;

    public ProbeServerViewModel(DeviceProfile probe, Func<bool> busBusy)
    {
        _probe = probe;
        _busBusy = busBusy;
        // not during a run or calibration: a second client on the probe server can empty the
        // error queue. The probe of the run uses that queue to catch a rejected frequency
        CheckCommand = new RelayCommand(async () => await CheckAsync(), () => !IsBusy && !_busBusy());
        StartServerCommand = new RelayCommand(async () => await StartServerAsync(), () => !IsBusy && CanStart && !_busBusy());
        LaserOnCommand = new RelayCommand(async () => await SetLaserAsync(true), () => !IsBusy && !_busBusy());
        LaserOffCommand = new RelayCommand(async () => await SetLaserAsync(false), () => !IsBusy && !_busBusy());
    }

    public static bool AppliesTo(DeviceProfile p) =>
        p.Class == DeviceClass.FieldProbe && p.TransportUri.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase);

    public RelayCommand CheckCommand { get; }
    public RelayCommand StartServerCommand { get; }
    public RelayCommand LaserOnCommand { get; }
    public RelayCommand LaserOffCommand { get; }

    /// <summary>The server can be started only on the PC that its address names.</summary>
    public bool CanStart => LumiloopServer.IsLocal(_probe);
    public string ExePath => LumiloopServer.ExePath(_probe);

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }

    private string _statusText = "Not checked. Click Check.";
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

    public ProbeServerStatus? LastStatus { get; private set; }

    private ITransport NewTransport() => TransportFactory.Create(_probe.TransportUri, null);

    private static void Trace(string type, string detail) => TransportTrace.Current?.Mark(type, detail);

    public async Task<ProbeServerStatus> CheckAsync()
    {
        IsBusy = true;
        try
        {
            var running = CanStart ? (LumiloopServer.IsProcessRunning(_probe) ? "process running" : "process NOT running") : "remote host";
            var status = await Task.Run(() => LumiloopServer.Query(NewTransport()));
            LastStatus = status;
            StatusText = status.Reachable
                ? $"{status.Summary}  ({status.Idn})"
                : $"{status.Summary}  [{running}]" + (CanStart && !LumiloopServer.IsProcessRunning(_probe) ? " — click Start server." : "");
            Trace("probe.server", $"{_probe.Name}: {StatusText}");
            return status;
        }
        catch (Exception ex)
        {
            // a bad address, a share that is down: the pane says it, never the crash dialog (A-3)
            StatusText = $"Check failed: {ex.Message}";
            Trace("probe.server", $"{_probe.Name}: {StatusText}");
            return LastStatus = new ProbeServerStatus(false, "", null, null, false, false, "", null, null, ex.Message);
        }
        finally { IsBusy = false; }
    }

    private async Task StartServerAsync()
    {
        IsBusy = true;
        try
        {
            if (LumiloopServer.IsProcessRunning(_probe))
            {
                StatusText = "The server process is already running. Check in progress…";
            }
            else
            {
                StatusText = $"The program starts {ExePath}…";
                LumiloopServer.StartProcess(ExePath);
                Trace("probe.server", $"{_probe.Name}: started {ExePath}");
            }
            // the server takes a short time to open its listening socket
            for (var i = 0; i < 20; i++)
            {
                await Task.Delay(750);
                var status = await Task.Run(() => LumiloopServer.Query(NewTransport(), 1500));
                if (status.Reachable)
                {
                    LastStatus = status;
                    StatusText = $"Server started. {status.Summary}" +
                                 (status.LaserEnabled is false ? " — click Laser on when the fibres are seated." : "");
                    return;
                }
            }
            StatusText = "The server process started but does not answer on its port after 15 s. Look for an error in its window, then click Check.";
        }
        catch (Exception ex)
        {
            StatusText = $"Could not start the server: {ex.Message}";
            Trace("probe.server", $"{_probe.Name}: {StatusText}");
        }
        finally { IsBusy = false; }
    }

    private async Task SetLaserAsync(bool on)
    {
        if (on && Dialogs.Show(
                "Enable the LSProbe supply laser?\n\n" +
                "Before you click Yes, make sure that:\n" +
                "  • the two fibres are seated at the probe head and at the interface box\n" +
                "  • no person touches the probe or the fibres\n\n" +
                "The laser supplies power to the probe head through the fibre. A run never switches on the laser: only you can switch it on, and only here. " +
                "Switch off the laser again before a person touches the probe.",
                "Caffeinated EMC — Laser on", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            StatusText = on ? "Laser on. The program waits for the ready report…" : "Laser off…";
            Trace("probe.laser", $"{_probe.Name}: operator requested laser {(on ? "ON" : "OFF")}");
            var result = await Task.Run(() => LumiloopServer.SetLaser(NewTransport(), on, TimeSpan.FromSeconds(45),
                line => Trace("probe.laser", $"{_probe.Name}: {line}")));
            Trace("probe.laser", $"{_probe.Name}: {result.Detail}");
            if (result.SafetyTurnOff)
            {
                StatusText = "⚠ " + result.Detail;
                Dialogs.Show(result.Detail, "Caffeinated EMC — Laser safety turn-off", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            // and then the full status: ready to measure, calibration found, range
            var status = await Task.Run(() => LumiloopServer.Query(NewTransport()));
            LastStatus = status;
            StatusText = result.Succeeded ? $"{result.Detail}. {status.Summary}" : $"{result.Detail}. {status.Summary}";
        }
        catch (Exception ex)
        {
            // the state of the laser is then unknown from here: the program tells the operator to look, and does not reassure the operator
            StatusText = $"⚠ Laser {(on ? "on" : "off")} request failed: {ex.Message}. Its state is unknown. Look at the LUMILOOP server window.";
            Trace("probe.laser", $"{_probe.Name}: {StatusText}");
        }
        finally { IsBusy = false; }
    }
}
