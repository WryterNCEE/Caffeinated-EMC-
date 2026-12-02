using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Lumiloop;

namespace Caffeinated.Tests;

/// <summary>
/// Caffeinated EMC checks and drives the LUMILOOP TCP Server. These tests protect three things. The
/// status read is query-only and never throws at the operator. The laser routine sends exactly one
/// setting command, waits for READY, and stops immediately on the safety turn-off. The program
/// reports a server that is not there as such, not as a probe that is off.
/// </summary>
public class LumiloopServerTests
{
    /// <summary>The answers of the server as the lab saw them on the bench 2026-09-21. A test can script them for each state.</summary>
    private sealed class ServerWire : ITransport
    {
        public bool Up { get; set; } = true;
        public string LasEn { get; set; } = "0";
        public string LasRdy { get; set; } = "0";
        public string LasTo { get; set; } = "0";
        public string MeasRdy { get; set; } = "0";
        public string Serial { get; set; } = "NAN";
        public string FMin { get; set; } = "NAN";
        public string FMax { get; set; } = "NAN";
        public string Err { get; set; } = "0,\"No error\"";
        /// <summary>Polls of LAS:RDY? before it answers 1 (the bench probe took 6 s).</summary>
        public int PollsUntilReady { get; set; } = 2;
        public List<string> Sent { get; } = new();
        private string _last = "";
        private int _polls;

        public string Descriptor => "fake://lumiloop";
        public bool IsOpen { get; private set; }
        public void Open() { if (!Up) throw new TransportException("tcp://127.0.0.1:10000: connection refused"); IsOpen = true; }
        public void Close() => IsOpen = false;
        public void Write(string command)
        {
            _last = command; Sent.Add(command);
            if (command.StartsWith(":SYST:LAS:EN ", StringComparison.Ordinal)) { LasEn = command[^1..]; if (LasEn == "0") LasRdy = "0"; }
        }
        public string ReadLine(int timeoutMs) => _last switch
        {
            "*IDN?" => "LUMILOOP,LSProbe,1.x/2.x,Aug 15 2025,11:33:24",
            ":SYST:LAS:EN?" => LasEn,
            ":SYST:LAS:RDY?" => LasEn == "1" && ++_polls >= PollsUntilReady ? (LasRdy = "1") : LasRdy,
            ":SYST:LAS:TO?" => LasTo,
            ":MEAS:RDY?" => MeasRdy,
            ":MEAS:SER?" => Serial,
            ":SYST:FREQ:MIN?" => FMin,
            ":SYST:FREQ:MAX?" => FMax,
            ":SYST:ERR?" => Err,
            _ => ""
        };
        public string Query(string command, int timeoutMs) { Write(command); return ReadLine(timeoutMs); }
        public void Clear() { }
        public void Dispose() => Close();
    }

    [Fact]
    public void A_server_that_is_not_there_is_reported_as_such_without_throwing()
    {
        var wire = new ServerWire { Up = false };
        var status = LumiloopServer.Query(wire);
        Assert.False(status.Reachable);
        Assert.Contains("does NOT answer", status.Summary);
        Assert.Contains("refused", status.Error);
        Assert.Empty(wire.Sent);
    }

    [Fact]
    public void Laser_off_is_the_first_thing_said_and_nothing_is_set()
    {
        var wire = new ServerWire();
        var status = LumiloopServer.Query(wire);
        Assert.True(status.Reachable);
        Assert.Equal("server up · laser OFF", status.Summary);
        Assert.Equal("?", status.Serial);
        Assert.DoesNotContain(wire.Sent, s => !s.EndsWith('?'));   // query-only
        Assert.False(wire.IsOpen);                                    // and it closed its connection
    }

    [Fact]
    public void Ready_reports_the_probe_and_its_calibrated_range_and_no_cal_data_is_named()
    {
        var wire = new ServerWire { LasEn = "1", LasRdy = "1", MeasRdy = "1", Serial = "935", FMin = "30000000", FMax = "8200000000" };
        var status = LumiloopServer.Query(wire);
        Assert.Equal("READY · probe 935 · 30–8.2 GHz", status.Summary);

        var noCal = new ServerWire { LasEn = "1", LasRdy = "1", MeasRdy = "0", Err = "-200,\"Execution error;No calibration data  for FP935:1.2:CI970\"" };
        Assert.Contains("NOT READY to measure — -200,Execution error;No calibration data  for FP935:1.2:CI970", LumiloopServer.Query(noCal).Summary);
        var drained = new ServerWire { LasEn = "1", LasRdy = "1", MeasRdy = "0" };
        Assert.Contains("probe head not connected", LumiloopServer.Query(drained).Summary);

        var tripped = new ServerWire { LasEn = "1", LasTo = "1" };
        Assert.Contains("SAFETY TURN-OFF", LumiloopServer.Query(tripped).Summary);
    }

    [Fact]
    public void Laser_on_sends_one_setting_command_and_waits_for_ready()
    {
        var wire = new ServerWire { PollsUntilReady = 3 };
        var log = new List<string>();
        var result = LumiloopServer.SetLaser(wire, true, TimeSpan.FromSeconds(60), log.Add, sleep: _ => true);

        Assert.True(result.Succeeded);
        Assert.True(result.Ready);
        Assert.Equal(1, wire.Sent.Count(s => !s.EndsWith('?')));
        Assert.Equal(":SYST:LAS:EN 1", wire.Sent.Single(s => !s.EndsWith('?')));
        Assert.Contains(log, l => l.Contains("LAS:RDY 1"));
        Assert.False(wire.IsOpen);
    }

    [Fact]
    public void The_safety_turn_off_ends_the_wait_at_once_and_names_the_fibres()
    {
        var wire = new ServerWire { PollsUntilReady = 99 };
        var polls = 0;
        wire.LasTo = "0";
        var result = LumiloopServer.SetLaser(wire, true, TimeSpan.FromSeconds(60), null, sleep: _ => { if (++polls == 2) wire.LasTo = "1"; return true; });

        Assert.False(result.Succeeded);
        Assert.True(result.SafetyTurnOff);
        Assert.Contains("fibre", result.Detail);
        Assert.Equal(2, polls);
    }

    [Fact]
    public void Laser_off_is_confirmed_and_a_cancelled_wait_leaves_the_laser_as_commanded()
    {
        var wire = new ServerWire { LasEn = "1", LasRdy = "1" };
        var off = LumiloopServer.SetLaser(wire, false, TimeSpan.Zero, null, sleep: _ => true);
        Assert.True(off.Succeeded);
        Assert.Equal("laser off", off.Detail);

        var cancelled = LumiloopServer.SetLaser(new ServerWire { PollsUntilReady = 99 }, true, TimeSpan.FromSeconds(60), null, sleep: _ => false);
        Assert.False(cancelled.Succeeded);
        Assert.Equal("cancelled", cancelled.Detail);
    }

    [Fact]
    public void Server_location_and_executable_come_from_the_profile_with_sane_defaults()
    {
        var local = new DeviceProfile { Class = DeviceClass.FieldProbe, TransportUri = "tcp://127.0.0.1:10000" };
        Assert.True(LumiloopServer.IsLocal(local));
        Assert.Equal(LumiloopServer.DefaultExe, LumiloopServer.ExePath(local));
        Assert.Equal("LUMILOOP_TCP_Server", LumiloopServer.ProcessName(local));

        var remote = new DeviceProfile { Class = DeviceClass.FieldProbe, TransportUri = "tcp://192.168.1.20:10000", Quirks = { ["serverExe"] = @"D:\LL\bin\Server.exe" } };
        Assert.False(LumiloopServer.IsLocal(remote));
        Assert.Equal(@"D:\LL\bin\Server.exe", LumiloopServer.ExePath(remote));

        Assert.Throws<FileNotFoundException>(() => LumiloopServer.StartProcess(@"C:\definitely\not\here\server.exe"));
    }
}
