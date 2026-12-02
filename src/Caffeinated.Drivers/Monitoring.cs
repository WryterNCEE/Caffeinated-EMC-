using System.Collections.Concurrent;
using System.IO.Ports;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Caffeinated.Core;

namespace Caffeinated.Drivers;

/// <summary>One sample of one channel during one dwell.</summary>
public sealed record ChannelSample(EutVerdict Verdict, string Detail);

/// <summary>
/// A live EUT monitor channel (P1.5, design-plan §10). The run starts it before RF, samples it one
/// time for each dwell, and stops it on every exit path. Implementations must make failures
/// *diagnosable*: the Detail string is the text that goes into the session log.
/// </summary>
public interface IMonitorChannel : IDisposable
{
    string Name { get; }
    MonitorPolicy Policy { get; }
    void Start();
    ChannelSample Sample();
}

/// <summary>
/// Replaces a channel that the template configures but that the program could not make or start (no
/// ROI layout, or a COM port that does not open). Every sample is Inconclusive and gives the reason.
/// The record then shows a monitor that did not run. It never shows points that read "not monitored",
/// or Ok from the result of a different channel, while the header of the report continues to name the
/// camera.
/// </summary>
public sealed class UnavailableChannel(string name, MonitorPolicy policy, string why) : IMonitorChannel
{
    public string Name => name;
    public MonitorPolicy Policy => policy;
    public void Start() { }
    public ChannelSample Sample() => new(EutVerdict.Inconclusive, $"{name} is NOT monitoring: {why}");
    public void Dispose() { }
}

/// <summary>
/// Makes full lines from a byte stream that arrives in pieces. A serial port gives the bytes that
/// it has at that time. Thus "FAULT: brownout" that arrives as "FAU" + "LT: brownout" must be judged
/// as one line. It must not be judged as two lines that match nothing, or as a first fragment that
/// fails the expected reply. A line ends at a line feed OR a carriage return (much firmware sends
/// only CR). <see cref="Flush"/> gives a line that the EUT never completed, after the port became
/// quiet. As a result, the monitor judges all the text that an EUT sent.
/// </summary>
public sealed class LineAssembler
{
    private readonly System.Text.StringBuilder _partial = new();
    private readonly object _gate = new();

    /// <summary>The lines that this chunk completed, in sequence, without their line ends.</summary>
    public List<string> Feed(string chunk)
    {
        var lines = new List<string>();
        lock (_gate)
        {
            foreach (var c in chunk)
            {
                if (c is not ('\n' or '\r')) { _partial.Append(c); continue; }
                // CR, LF and CR LF each end a line. The empty "line" between a CR and its LF is not a line
                if (_partial.Length > 0) lines.Add(_partial.ToString());
                _partial.Clear();
            }
            // a peer that never sends a line end: the text that it sent until now is a line, and is not discarded
            if (_partial.Length > 4096)
            {
                lines.Add(_partial.ToString());
                _partial.Clear();
            }
        }
        return lines;
    }

    /// <summary>The line that started and is not complete, in its present condition. This is for the time after the port became quiet. Null if there is no such line.</summary>
    public string? Flush()
    {
        lock (_gate)
        {
            if (_partial.Length == 0) return null;
            var line = _partial.ToString();
            _partial.Clear();
            return line;
        }
    }

    /// <summary>Discards a line that started and is not complete (before a poll: the reply of the poll then starts with no old text).</summary>
    public void Reset() { lock (_gate) _partial.Clear(); }
}

/// <summary>The patterns in the configuration of a monitor. This class matches them so that a bad pattern cannot hang a run or stop a run.</summary>
public static class MonitorPatterns
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(250);

    public static bool IsMatch(string line, string pattern) => Regex.IsMatch(line, pattern, RegexOptions.None, Limit);

    /// <summary>The problem with a pattern as it was typed, or null. The plan gives it before RF.</summary>
    public static string? Problem(string pattern)
    {
        if (pattern.Length == 0) return null;
        try { _ = new Regex(pattern); return null; }
        catch (ArgumentException ex) { return ex.Message; }
    }
}

public static class MonitorChannelFactory
{
    public static IMonitorChannel Create(MonitorChannelConfig config) => config.Type switch
    {
        MonitorChannelType.Ping => new PingChannel(config),
        MonitorChannelType.Tcp => new TcpChannel(config),
        MonitorChannelType.Serial => new SerialChannel(config),
        MonitorChannelType.Video => throw new InvalidOperationException(
            "The app makes the video channels from the ROI layout of the Rehearse tab (Caffeinated.Video) — this factory does not make them"),
        _ => throw new ArgumentOutOfRangeException(nameof(config), $"Unknown channel type {config.Type}")
    };
}

/// <summary>ICMP reachability: the EUT answers pings until it does not.</summary>
public sealed class PingChannel : IMonitorChannel
{
    private readonly MonitorChannelConfig _cfg;
    public string Name => _cfg.Name;
    public MonitorPolicy Policy => _cfg.Policy;

    public PingChannel(MonitorChannelConfig cfg) => _cfg = cfg;

    public void Start() { }

    public ChannelSample Sample()
    {
        try
        {
            using var ping = new Ping();
            var reply = ping.Send(_cfg.Target, _cfg.TimeoutMs);
            return reply.Status == IPStatus.Success
                ? new ChannelSample(EutVerdict.Ok, $"ping {_cfg.Target}: {reply.RoundtripTime} ms")
                : new ChannelSample(EutVerdict.Fail, $"ping {_cfg.Target}: {reply.Status}");
        }
        catch (Exception ex)
        {
            // a problem with the resolver or the adapter is a monitoring problem, not proof of an EUT failure
            return new ChannelSample(EutVerdict.Inconclusive, $"ping {_cfg.Target}: {ex.Message}");
        }
    }

    public void Dispose() { }
}

/// <summary>TCP connect probe: the EUT's service accepts connections until it does not.</summary>
public sealed class TcpChannel : IMonitorChannel
{
    private readonly MonitorChannelConfig _cfg;
    public string Name => _cfg.Name;
    public MonitorPolicy Policy => _cfg.Policy;

    public TcpChannel(MonitorChannelConfig cfg) => _cfg = cfg;

    public void Start() { }

    public ChannelSample Sample()
    {
        try
        {
            using var client = new TcpClient();
            var connect = client.ConnectAsync(_cfg.Target, _cfg.Port);
            return connect.Wait(_cfg.TimeoutMs) && client.Connected
                ? new ChannelSample(EutVerdict.Ok, $"tcp {_cfg.Target}:{_cfg.Port}: open")
                : new ChannelSample(EutVerdict.Fail, $"tcp {_cfg.Target}:{_cfg.Port}: no connection within {_cfg.TimeoutMs} ms");
        }
        catch (Exception ex)
        {
            var root = ex is AggregateException { InnerException: not null } agg ? agg.InnerException! : ex;
            return new ChannelSample(VerdictFor(root), $"tcp {_cfg.Target}:{_cfg.Port}: {root.Message}");
        }
    }

    /// <summary>
    /// If the EUT refuses or does not answer, that is the EUT. If a name does not resolve, or the network
    /// of this PC is down, that is the monitoring. A monitoring problem is Inconclusive, never a Fail.
    /// </summary>
    public static EutVerdict VerdictFor(Exception connectFailure) =>
        connectFailure is SocketException { SocketErrorCode: SocketError.ConnectionRefused or SocketError.TimedOut or
            SocketError.ConnectionReset or SocketError.HostUnreachable or SocketError.HostDown }
            ? EutVerdict.Fail : EutVerdict.Inconclusive;

    public void Dispose() { }
}

/// <summary>
/// Serial EUT monitor. Passive: a reader thread buffers lines, and each sample judges the
/// traffic since the last sample (error pattern → Fail, silence timeout → Fail, expected
/// pattern present or any traffic → Ok). Active: each sample writes PollCommand, and
/// the reply must match ExpectPattern. Line evaluation is a pure static, so that a unit test
/// can test the logic without a COM port.
/// </summary>
public sealed class SerialChannel : IMonitorChannel
{
    private readonly MonitorChannelConfig _cfg;
    private readonly ConcurrentQueue<string> _lines = new();
    private readonly LineAssembler _assembler = new();
    private SerialPort? _port;
    private long _lastTrafficTicks = DateTime.UtcNow.Ticks;

    public string Name => _cfg.Name;
    public MonitorPolicy Policy => _cfg.Policy;

    public SerialChannel(MonitorChannelConfig cfg) => _cfg = cfg;

    public void Start()
    {
        _port = new SerialPort(_cfg.Target, _cfg.BaudRate)
        {
            ReadTimeout = _cfg.TimeoutMs,
            WriteTimeout = _cfg.TimeoutMs,
            NewLine = "\n"
        };
        _port.DataReceived += OnData;
        _port.Open();
        _lastTrafficTicks = DateTime.UtcNow.Ticks;
    }

    private void OnData(object sender, SerialDataReceivedEventArgs e)
    {
        try
        {
            var chunk = _port?.ReadExisting();
            if (string.IsNullOrEmpty(chunk)) return;
            Interlocked.Exchange(ref _lastTrafficTicks, DateTime.UtcNow.Ticks);
            foreach (var line in _assembler.Feed(chunk)) _lines.Enqueue(line);
        }
        catch { /* the reader must never throw into the port thread */ }
    }

    public ChannelSample Sample()
    {
        if (_port is not { IsOpen: true })
            return new ChannelSample(EutVerdict.Inconclusive, $"serial {_cfg.Target}: port not open");

        // active poll mode
        if (_cfg.PollCommand.Length > 0)
        {
            try
            {
                _lines.Clear();
                _assembler.Reset();
                _port.WriteLine(_cfg.PollCommand);
                var deadline = DateTime.UtcNow.AddMilliseconds(_cfg.TimeoutMs);
                while (DateTime.UtcNow < deadline)
                {
                    if (_lines.TryDequeue(out var reply))
                        return MonitorPatterns.IsMatch(reply, _cfg.ExpectPattern)
                            ? new ChannelSample(EutVerdict.Ok, $"serial {_cfg.Target}: '{reply}'")
                            : new ChannelSample(EutVerdict.Fail, $"serial {_cfg.Target}: unexpected reply '{reply}'");
                    Thread.Sleep(20);
                }
                // a reply that came without a line end is still the reply
                if (_assembler.Flush() is { } unterminated)
                    return MonitorPatterns.IsMatch(unterminated, _cfg.ExpectPattern)
                        ? new ChannelSample(EutVerdict.Ok, $"serial {_cfg.Target}: '{unterminated}'")
                        : new ChannelSample(EutVerdict.Fail, $"serial {_cfg.Target}: unexpected reply '{unterminated}'");
                return new ChannelSample(EutVerdict.Fail, $"serial {_cfg.Target}: no reply to '{_cfg.PollCommand}' within {_cfg.TimeoutMs} ms");
            }
            catch (Exception ex)
            {
                return new ChannelSample(EutVerdict.Inconclusive, $"serial {_cfg.Target}: {ex.Message}");
            }
        }

        // passive watch mode
        var silenceMs = (DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastTrafficTicks)) / TimeSpan.TicksPerMillisecond;
        // the port was quiet for a full second: the text that came without a line end is a line, and the sample judges it
        // (a second, so that a line that the EUT continues to write is not cut in two and judged as halves)
        if (silenceMs > 1000 && _assembler.Flush() is { } unterminatedLine) _lines.Enqueue(unterminatedLine);
        var lines = new List<string>();
        while (_lines.TryDequeue(out var l)) lines.Add(l);
        // a pattern that the monitor cannot match (not a regular expression, or one that takes too much
        // time on this line) is a monitoring problem. The sample reports it as Inconclusive and never
        // throws it into a run with RF on
        try { return EvaluatePassive(_cfg, lines, silenceMs); }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            return new ChannelSample(EutVerdict.Inconclusive, $"serial {_cfg.Target}: its pattern could not be matched ({ex.Message})");
        }
    }


    /// <summary>Pure judgement of the passive watch. Unit tests test it without hardware.</summary>
    public static ChannelSample EvaluatePassive(MonitorChannelConfig cfg, IReadOnlyList<string> lines, long silenceMs)
    {
        if (cfg.ErrorPattern.Length > 0)
        {
            var bad = lines.FirstOrDefault(l => MonitorPatterns.IsMatch(l, cfg.ErrorPattern));
            if (bad is not null)
                return new ChannelSample(EutVerdict.Fail, $"serial {cfg.Target}: fault line '{bad}'");
        }

        if (cfg.SilenceTimeoutMs > 0 && lines.Count == 0 && silenceMs > cfg.SilenceTimeoutMs)
            return new ChannelSample(EutVerdict.Fail,
                $"serial {cfg.Target}: silent for {silenceMs} ms (limit {cfg.SilenceTimeoutMs} ms)");

        if (cfg.ExpectPattern.Length > 0)
        {
            return lines.Any(l => MonitorPatterns.IsMatch(l, cfg.ExpectPattern))
                ? new ChannelSample(EutVerdict.Ok, $"serial {cfg.Target}: heartbeat seen ({lines.Count} line(s))")
                : lines.Count > 0
                    ? new ChannelSample(EutVerdict.Degraded, $"serial {cfg.Target}: traffic but no heartbeat match ({lines.Count} line(s))")
                    : new ChannelSample(EutVerdict.Ok, $"serial {cfg.Target}: quiet (within silence limit)");
        }

        return new ChannelSample(EutVerdict.Ok,
            lines.Count > 0 ? $"serial {cfg.Target}: {lines.Count} line(s)" : $"serial {cfg.Target}: quiet");
    }

    public void Dispose()
    {
        if (_port is not null)
        {
            _port.DataReceived -= OnData;
            try { _port.Close(); } catch { }
            _port.Dispose();
            _port = null;
        }
    }
}
