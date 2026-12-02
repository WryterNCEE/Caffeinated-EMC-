using System.Net;
using System.Net.Sockets;
using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

public class MonitorTests
{
    /// <summary>A deterministic channel: it plays back a scripted sequence of verdicts.</summary>
    private sealed class ScriptedChannel : IMonitorChannel
    {
        private readonly Queue<EutVerdict> _script;
        public string Name { get; }
        public MonitorPolicy Policy { get; }
        public bool Started { get; private set; }
        public bool Disposed { get; private set; }

        public ScriptedChannel(string name, MonitorPolicy policy, params EutVerdict[] script)
        {
            Name = name;
            Policy = policy;
            _script = new Queue<EutVerdict>(script);
        }

        public void Start() => Started = true;
        public ChannelSample Sample()
        {
            var v = _script.Count > 0 ? _script.Dequeue() : EutVerdict.Ok;
            return new ChannelSample(v, $"scripted {v}");
        }
        public void Dispose() => Disposed = true;
    }

    private static async Task<TestSession> RunWith(TestWorld world, params IMonitorChannel[] channels)
    {
        var runner = new PlaybackRunner(
            world.NewGenerator(), world.NewMeter(), world.Setup,
            new Watchdog(maxReflectedW: 20),
            new PlaybackOptions { Monitors = channels });
        return await runner.RunAsync(world.BuildPlan(), new TestSession());
    }

    [Fact]
    public async Task Fail_with_failpoint_policy_fails_the_point_and_only_that_point()
    {
        var world = new TestWorld();
        var ch = new ScriptedChannel("eut", MonitorPolicy.FailPoint,
            EutVerdict.Ok, EutVerdict.Fail, EutVerdict.Ok); // fails on point 2 only
        var session = await RunWith(world, ch);

        Assert.Equal(PointVerdict.Pass, session.Points[0].Verdict);
        Assert.Equal(PointVerdict.Fail, session.Points[1].Verdict);
        Assert.Equal(PointVerdict.Pass, session.Points[2].Verdict);
        Assert.Equal(EutVerdict.Fail, session.Points[1].Eut);
        Assert.Contains(session.Events, e => e.Type == "point.fail");
        Assert.True(ch.Started);
        Assert.True(ch.Disposed); // the runner owns the lifecycle
    }

    [Fact]
    public async Task Fail_with_logonly_policy_records_but_never_alters_verdicts()
    {
        var world = new TestWorld();
        var session = await RunWith(world,
            new ScriptedChannel("eut", MonitorPolicy.LogOnly, EutVerdict.Ok, EutVerdict.Fail));

        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict));
        Assert.Equal(EutVerdict.Fail, session.Points[1].Eut); // still recorded for each point
        Assert.Contains(session.Events, e => e.Type == "monitor.fail");
    }

    [Fact]
    public async Task Transitions_log_once_not_per_point()
    {
        var world = new TestWorld();
        // Ok for point 1, Fail for the rest — one Ok transition, one Fail transition
        var script = new List<EutVerdict> { EutVerdict.Ok };
        script.AddRange(Enumerable.Repeat(EutVerdict.Fail, 50));
        var session = await RunWith(world,
            new ScriptedChannel("eut", MonitorPolicy.LogOnly, script.ToArray()));

        Assert.Equal(1, session.Events.Count(e => e.Type == "monitor.ok"));
        Assert.Equal(1, session.Events.Count(e => e.Type == "monitor.fail"));
    }

    [Fact]
    public async Task Unmonitored_runs_record_notmonitored()
    {
        var world = new TestWorld();
        var session = await RunWith(world);
        Assert.All(session.Points, p => Assert.Equal(EutVerdict.NotMonitored, p.Eut));
    }

    [Fact]
    public void Tcp_channel_sees_open_and_closed_ports()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            var open = new TcpChannel(new MonitorChannelConfig
                { Name = "t", Type = MonitorChannelType.Tcp, Target = "127.0.0.1", Port = port, TimeoutMs = 2000 });
            Assert.Equal(EutVerdict.Ok, open.Sample().Verdict);
        }
        finally { listener.Stop(); }

        var closed = new TcpChannel(new MonitorChannelConfig
            { Name = "t", Type = MonitorChannelType.Tcp, Target = "127.0.0.1", Port = TestPorts.Closed(), TimeoutMs = 800 });
        Assert.Equal(EutVerdict.Fail, closed.Sample().Verdict);
    }

    [Fact]
    public void Serial_passive_evaluation_judges_lines_without_hardware()
    {
        var cfg = new MonitorChannelConfig
        {
            Name = "s", Type = MonitorChannelType.Serial, Target = "COM3",
            ErrorPattern = "ERR|FAULT|reboot",
            ExpectPattern = "HB",
            SilenceTimeoutMs = 5000
        };

        // a fault line wins, with or without heartbeats
        var fail = SerialChannel.EvaluatePassive(cfg, new[] { "HB ok", "FAULT: brownout" }, silenceMs: 10);
        Assert.Equal(EutVerdict.Fail, fail.Verdict);
        Assert.Contains("brownout", fail.Detail);

        // heartbeat present → Ok
        Assert.Equal(EutVerdict.Ok, SerialChannel.EvaluatePassive(cfg, new[] { "HB 1234" }, 10).Verdict);

        // traffic but no heartbeat match → Degraded
        Assert.Equal(EutVerdict.Degraded, SerialChannel.EvaluatePassive(cfg, new[] { "boot banner" }, 10).Verdict);

        // silence longer than the limit → Fail
        Assert.Equal(EutVerdict.Fail, SerialChannel.EvaluatePassive(cfg, Array.Empty<string>(), 6000).Verdict);

        // silence shorter than the limit → Ok
        Assert.Equal(EutVerdict.Ok, SerialChannel.EvaluatePassive(cfg, Array.Empty<string>(), 1000).Verdict);

        // pure logger config (no patterns, no silence limit): everything is Ok
        var logger = new MonitorChannelConfig { Name = "s", Target = "COM3" };
        Assert.Equal(EutVerdict.Ok, SerialChannel.EvaluatePassive(logger, Array.Empty<string>(), 999999).Verdict);
    }
}
