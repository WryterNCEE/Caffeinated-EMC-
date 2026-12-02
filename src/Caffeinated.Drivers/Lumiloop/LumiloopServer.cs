using System.Diagnostics;
using System.Globalization;
using Caffeinated.Core;

namespace Caffeinated.Drivers.Lumiloop;

/// <summary>What the LUMILOOP TCP Server says about itself and the probe behind it, in one read.</summary>
public sealed record ProbeServerStatus(
    bool Reachable,
    string Idn,
    bool? LaserEnabled,
    bool? LaserReady,
    bool SafetyTurnOff,
    bool MeasReady,
    string Serial,
    double? FreqMinHz,
    double? FreqMaxHz,
    string Error)
{
    /// <summary>One line that an operator acts on.</summary>
    public string Summary
    {
        get
        {
            if (!Reachable) return $"the server does NOT answer — {Error}";
            if (SafetyTurnOff) return "LASER SAFETY TURN-OFF operated — examine the fibres before you enable the laser again";
            if (LaserEnabled is false) return "server up · laser OFF";
            if (LaserReady is false) return "server up · laser enabled, not ready yet";
            // the error queue names a missing calibration set, but only one time. A check that comes after
            // a drain of the queue sees an empty queue and must still tell the other possible causes
            if (!MeasReady) return "server up · laser ready · NOT READY to measure" +
                                   (Error.Length > 0 ? $" — {Error}" : " — probe head not connected, start-up not complete, or no calibration data for its serial (the server window shows the cause)");
            var range = FreqMinHz is { } lo && FreqMaxHz is { } hi
                ? Invariant.Run(() => $" · {lo / 1e6:0.#}–{hi / 1e9:0.##} GHz") : "";
            return $"READY · probe {Serial}{range}";
        }
    }
}

public sealed record LaserResult(bool Succeeded, bool Ready, bool SafetyTurnOff, TimeSpan Took, string Detail);

/// <summary>
/// The LUMILOOP TCP Server. Caffeinated EMC can check it, start it and control its laser — from the
/// Device List and the Test Run tab, when the operator clicks. Each command here is a documented
/// LSProbe command (manual ch. 11–12) that the bench proved on 2026-09-21. This class sends nothing
/// to the probe that the lsprobe-query / lsprobe-laser bench scripts did not send.
///
/// A run, a survey or a calibration never switches the laser: the laser supplies power to the probe
/// head through a fibre. It must not come on while a fibre is not seated or a hand is on the probe.
/// Caffeinated EMC switches the laser HERE, on an explicit operator action, after a confirmation, and
/// writes every change to the diagnostic trace.
/// </summary>
public static class LumiloopServer
{
    public const string DefaultExe = @"C:\Program Files (x86)\LUMILOOP\bin\LUMILOOP_TCP_Server.exe";
    public const string DefaultProcessName = "LUMILOOP_TCP_Server";

    /// <summary>The quirk "serverExe" on the probe profile. If there is none, the standard install path.</summary>
    public static string ExePath(DeviceProfile probe) =>
        probe.Quirks.TryGetValue("serverExe", out var s) && s.Length > 0 ? s : DefaultExe;

    public static string ProcessName(DeviceProfile probe) =>
        probe.Quirks.TryGetValue("serverProcess", out var s) && s.Length > 0 ? s : DefaultProcessName;

    /// <summary>True if the transport points to this PC — the only condition in which Caffeinated EMC can start the server.</summary>
    public static bool IsLocal(DeviceProfile probe)
    {
        var uri = probe.TransportUri;
        if (!uri.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase)) return false;
        var host = uri[6..].Split(':', '/', '?')[0];
        return host is "127.0.0.1" or "localhost" or "::1" || host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsProcessRunning(DeviceProfile probe) =>
        Process.GetProcessesByName(ProcessName(probe)).Length > 0;

    /// <summary>Asks the server for everything on which the readiness of a witness depends. Query-only.</summary>
    public static ProbeServerStatus Query(ITransport transport, int timeoutMs = 3000)
    {
        try
        {
            transport.Open();
            string Ask(string q) => transport.Query(q, timeoutMs).Trim();
            bool? Flag(string q) => Ask(q) switch { "1" => true, "0" => false, _ => null };
            double? Num(string q) => double.TryParse(Ask(q), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;

            var idn = Ask("*IDN?");
            var lasEn = Flag(":SYST:LAS:EN?");
            var lasRdy = Flag(":SYST:LAS:RDY?");
            var lasTo = Flag(":SYST:LAS:TO?") == true;
            var measRdy = Flag(":MEAS:RDY?") == true;
            var serial = Ask(":MEAS:SER?");
            var fmin = Num(":SYST:FREQ:MIN?");
            var fmax = Num(":SYST:FREQ:MAX?");
            // the error queue names a missing calibration set exactly ("No calibration data for FP935…")
            var err = Ask(":SYST:ERR?");
            var errText = err.StartsWith("0,", StringComparison.Ordinal) ? "" : err.Replace("\"", "");
            return new ProbeServerStatus(true, idn, lasEn, lasRdy, lasTo, measRdy,
                serial.Equals("NAN", StringComparison.OrdinalIgnoreCase) ? "?" : serial, fmin, fmax, errText);
        }
        catch (Exception ex) when (ex is TransportException or TimeoutException or ScpiException)
        {
            return new ProbeServerStatus(false, "", null, null, false, false, "", null, null, ex.Message);
        }
        finally
        {
            try { transport.Close(); } catch { /* a status read never throws when it closes the transport */ }
        }
    }

    /// <summary>Starts the server process. Does not wait: poll with <see cref="Query"/> until it answers.</summary>
    public static void StartProcess(string exePath)
    {
        if (!File.Exists(exePath))
            throw new FileNotFoundException($"LUMILOOP TCP Server is not at '{exePath}'. Set the probe's quirk serverExe to the location of the installed server", exePath);
        Process.Start(new ProcessStartInfo(exePath)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? ""
        });
    }

    /// <summary>
    /// Switches the supply laser. For an enable, waits until the laser reports ready (6 s on the bench
    /// probe) — or until the safety turn-off, which stops the wait immediately. The only setting command
    /// that this method sends is :SYST:LAS:EN.
    /// </summary>
    public static LaserResult SetLaser(ITransport transport, bool on, TimeSpan wait, Action<string>? log = null,
                                       Func<TimeSpan, bool>? sleep = null)
    {
        sleep ??= t => { Thread.Sleep(t); return true; };
        var sw = Stopwatch.StartNew();
        try
        {
            transport.Open();
            string Ask(string q) => transport.Query(q, 3000).Trim();

            // the queue of the server stays after a connection closes: the entries that an earlier client left in it are not the verdict of this command
            for (var i = 0; i < 20 && !Ask(":SYST:ERR?").StartsWith("0,", StringComparison.Ordinal); i++) { }
            transport.Write($":SYST:LAS:EN {(on ? 1 : 0)}");
            var err = Ask(":SYST:ERR?");
            log?.Invoke($":SYST:LAS:EN {(on ? 1 : 0)} sent · error queue: {err}");
            if (!err.StartsWith("0,", StringComparison.Ordinal))
                return new LaserResult(false, false, false, sw.Elapsed, $"the server rejected the command: {err}");

            if (!on)
            {
                sleep(TimeSpan.FromSeconds(1));
                var still = Ask(":SYST:LAS:EN?");
                return new LaserResult(still == "0", false, false, sw.Elapsed, still == "0" ? "laser off" : $"the laser still reports that it is enabled ({still})");
            }

            while (sw.Elapsed < wait)
            {
                if (!sleep(TimeSpan.FromSeconds(2))) return new LaserResult(false, false, false, sw.Elapsed, "cancelled");
                var rdy = Ask(":SYST:LAS:RDY?");
                var to = Ask(":SYST:LAS:TO?");
                log?.Invoke($"t+{sw.Elapsed.TotalSeconds:0}s  LAS:RDY {rdy}  LAS:TO {to}");
                if (to == "1")
                    return new LaserResult(false, false, true, sw.Elapsed,
                        "the safety turn-off stopped the laser: a fibre is not seated or the probe head is not connected. Correct the fault before you enable the laser again");
                if (rdy == "1")
                    return new LaserResult(true, true, false, sw.Elapsed, $"laser ready after {sw.Elapsed.TotalSeconds:0} s");
            }
            return new LaserResult(false, false, false, sw.Elapsed, $"laser enabled but not ready after {wait.TotalSeconds:0} s");
        }
        catch (Exception ex) when (ex is TransportException or TimeoutException or ScpiException)
        {
            return new LaserResult(false, false, false, sw.Elapsed, ex.Message);
        }
        finally
        {
            try { transport.Close(); } catch { }
        }
    }
}
