using System.Diagnostics;

namespace Caffeinated.Drivers;

/// <summary>
/// The recorder of the bench: a raw trace of everything, with timestamps. It contains every
/// SCPI command that was sent and every reply that was received (with timing), every open/close,
/// and each high-level mark that the app copies in. This full trace is the complement of the
/// selected events of the session events.log. When something operates incorrectly on real
/// hardware, this is the file that shows exactly what went through the wire.
///
/// Ambient by design: set <see cref="Current"/> one time (the app does this for each launch), and
/// every transport that <see cref="TransportFactory"/> makes is wrapped to write here.
/// Never throws: a diagnostic must not be able to break a run.
/// </summary>
public sealed class TransportTrace : IDisposable
{
    /// <summary>If this is set, TransportFactory wraps new transports so that their I/O is traced.</summary>
    public static TransportTrace? Current { get; set; }

    private readonly object _gate = new();
    private readonly TextWriter _writer;
    private readonly Stopwatch _sw = Stopwatch.StartNew();

    public string Path { get; }

    public TransportTrace(string path)
    {
        Path = path;
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _writer = new StreamWriter(path, append: true) { AutoFlush = true };
        Line("trace", $"opened {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
    }

    /// <summary>One raw line. Its prefix is the wall-clock time and the ms since the trace opened.</summary>
    public void Line(string category, string text)
    {
        try
        {
            lock (_gate)
                _writer.WriteLine($"{DateTime.Now:HH:mm:ss.fff} +{_sw.ElapsedMilliseconds,8}ms  {category,-9} {text}");
        }
        catch { /* a diagnostic must never break the thing that it observes */ }
    }

    /// <summary>Copies a high-level app event (run/cal/scan/watchdog) into the same timeline.</summary>
    public void Mark(string type, string detail) => Line("event", $"{type}  {detail}");

    public void Dispose()
    {
        Line("trace", "closed");
        lock (_gate) { try { _writer.Dispose(); } catch { } }
    }
}

/// <summary>
/// A decorator that traces every operation of an inner transport. The factory does the wrap, thus it
/// is not necessary for a concrete transport (VISA, TCP, virtual) to know about tracing.
/// </summary>
public sealed class TracingTransport : ITransport
{
    private readonly ITransport _inner;
    private readonly TransportTrace _trace;

    public TracingTransport(ITransport inner, TransportTrace trace)
    {
        _inner = inner;
        _trace = trace;
    }

    public string Descriptor => _inner.Descriptor;
    public bool IsOpen => _inner.IsOpen;

    public void Open()
    {
        _trace.Line("open", _inner.Descriptor);
        try { _inner.Open(); }
        catch (Exception ex) { _trace.Line("open", $"FAILED: {ex.Message}"); throw; }
    }

    public void Close()
    {
        _trace.Line("close", _inner.Descriptor);
        _inner.Close();
    }

    public void Write(string command)
    {
        _trace.Line("tx", command);
        _inner.Write(command);
    }

    public void WriteRaw(string command)
    {
        _trace.Line("tx-raw", command);
        _inner.WriteRaw(command);
    }

    public string ReadLine(int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        try { var r = _inner.ReadLine(timeoutMs); _trace.Line("rx", $"{r}   ({sw.ElapsedMilliseconds} ms)"); return r; }
        catch (Exception ex) { _trace.Line("rx", $"(no reply: {ex.GetType().Name} {ex.Message}, {sw.ElapsedMilliseconds} ms)"); throw; }
    }

    public string Query(string command, int timeoutMs)
    {
        _trace.Line("tx", command);
        var sw = Stopwatch.StartNew();
        try { var r = _inner.Query(command, timeoutMs); _trace.Line("rx", $"{r}   ({sw.ElapsedMilliseconds} ms)"); return r; }
        catch (Exception ex) { _trace.Line("rx", $"(no reply: {ex.GetType().Name} {ex.Message}, {sw.ElapsedMilliseconds} ms)"); throw; }
    }

    public void Clear()
    {
        _trace.Line("clear", $"device clear → {_inner.Descriptor}");
        try { _inner.Clear(); }
        catch (Exception ex) { _trace.Line("clear", $"FAILED: {ex.Message}"); throw; }
    }

    public void Dispose() => _inner.Dispose();
}
