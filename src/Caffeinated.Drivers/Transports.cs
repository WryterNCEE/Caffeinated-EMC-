namespace Caffeinated.Drivers;

/// <summary>
/// Transport abstraction (design-plan §11.5): VISA, Prologix/AR488 serial, and
/// Virtual are all behind this. Transport identity is configuration, never code.
/// </summary>
public interface ITransport : IDisposable
{
    string Descriptor { get; }
    bool IsOpen { get; }
    void Open();
    void Close();
    void Write(string command);

    /// <summary>
    /// Writes exactly these characters, with no line terminator added. The relay commands of the
    /// TS-RSP are sent in this way (EMC32: <c>ibwrt("WD009210", 8)</c>, EOI on the last byte).
    /// Transports that have no terminator of their own to remove use <see cref="Write"/> as an alternative.
    /// </summary>
    void WriteRaw(string command) => Write(command);

    string ReadLine(int timeoutMs);
    string Query(string command, int timeoutMs);

    /// <summary>
    /// Device clear, rung 2 of the bus recovery ladder (§8.2): discards everything that is in
    /// transit in the two directions (this includes a late reply to a timed-out query) and does
    /// not change instrument settings. VISA = viClear (IEEE 488.2 SDC); TCP = drop and
    /// reconnect; virtual = discard pending replies. Throws TransportException if the
    /// clear itself is not possible.
    /// </summary>
    void Clear();
}

public sealed class TransportException : Exception
{
    public TransportException(string message) : base(message) { }
}

/// <summary>
/// The bus recovery ladder has no more rungs (§8.2): the instrument did not answer, and a device
/// clear plus one retry did not recover it. The operator sees this by design: a run that gets
/// this stops with outcome "bus-fault", never with a frozen app or a guessed value.
/// </summary>
public sealed class BusFaultException : Exception
{
    public string Instrument { get; }
    public string Command { get; }

    public BusFaultException(string instrument, string command, string detail, Exception? inner = null)
        : base($"Bus fault: {instrument} did not answer '{command}' — {detail}. " +
               "Examine the power, the cables and the bus address. It is possible that a power cycle of the instrument is necessary.", inner)
    {
        Instrument = instrument;
        Command = command;
    }
}

/// <summary>
/// Drivers that run the recovery ladder implement this, so that runners can log every rung.
/// This includes recoveries that are successful (an intermittent bus is evidence, not noise).
/// Event args are (type, detail), the same as in the session event log.
/// </summary>
public interface IBusRecoverySource
{
    event Action<string, string>? BusRecovery;
}

public static class TransportFactory
{
    /// <summary>
    /// visa://GPIB0::20::INSTR[?dll=path] · virtual://instrumentName ·
    /// tcp://host:port (LAN/LXI + the LUMILOOP LSProbe TCP Server) · prologix://COM7?addr=20
    /// </summary>
    public static ITransport Create(string uri, Caffeinated.Drivers.Virtual.VirtualBench? bench = null)
    {
        if (string.IsNullOrWhiteSpace(uri)) throw new TransportException("The transport URI is empty");
        var sep = uri.IndexOf("://", StringComparison.Ordinal);
        if (sep < 0) throw new TransportException($"The transport URI '{uri}' has an incorrect format");
        var scheme = uri[..sep].ToLowerInvariant();
        var rest = uri[(sep + 3)..];

        ITransport transport = scheme switch
        {
            "virtual" => bench is null
                ? throw new TransportException($"'{uri}': there is no virtual bench for this address")
                : CreateVirtual(rest, bench),
            "visa" => CreateVisa(rest),
            "tcp" => CreateTcp(rest),
            "prologix" => throw new TransportException(
                "the prologix:// transport is in the plan (design-plan §11.5), but the program does not have it at this time — hardware is necessary to do a test of it"),
            _ => throw new TransportException($"Unknown transport scheme '{scheme}' in '{uri}'")
        };

        // full-trace diagnostic: if a trace is active, the I/O of every transport is recorded
        return TransportTrace.Current is { } trace ? new TracingTransport(transport, trace) : transport;
    }

    /// <summary>virtual://name[?termchar=lf] — the same termchar option as visa://, for the no-EOI twin.</summary>
    private static ITransport CreateVirtual(string rest, Caffeinated.Drivers.Virtual.VirtualBench bench)
    {
        var q = rest.IndexOf('?');
        var name = q < 0 ? rest : rest[..q];
        var lineFeed = false;
        if (q >= 0)
            foreach (var pair in rest[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                if (kv.Length == 2 && kv[0].Equals("termchar", StringComparison.OrdinalIgnoreCase) && kv[1].Equals("lf", StringComparison.OrdinalIgnoreCase))
                    lineFeed = true;
                else throw new TransportException($"virtual://: the option '{pair}' is not supported (only termchar=lf)");
            }
        return new Caffeinated.Drivers.Virtual.VirtualTransport(bench.GetInstrument(name), lineFeed);
    }

    private static ITransport CreateTcp(string rest)
    {
        // host:port  (a trailing path/query is ignored — SCPI-over-TCP has no resource path)
        var hostPort = rest.Split('/', '?')[0];
        var c = hostPort.LastIndexOf(':');
        if (c <= 0 || !int.TryParse(hostPort[(c + 1)..], out var port))
            throw new TransportException($"tcp:// must have host:port, but the address has '{rest}'");
        return new TcpTransport(hostPort[..c], port);
    }

    private static ITransport CreateVisa(string rest)
    {
        // optional ?dll=<path> selects a specific VISA implementation (§11.5 dynamic loading);
        // ?termchar=lf ends reads at a line feed, for instruments that answer without EOI
        // (the IEC-TTL interface of the TS-RSP: without it, every reply looks like a timeout)
        string resource = rest;
        string? dll = null;
        var stopOnLf = false;
        var q = rest.IndexOf('?');
        if (q >= 0)
        {
            resource = rest[..q];
            var query = rest[(q + 1)..];
            foreach (var kv in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = kv.IndexOf('=');
                if (eq <= 0) continue;
                var key = kv[..eq];
                var value = Uri.UnescapeDataString(kv[(eq + 1)..]);
                if (key.Equals("dll", StringComparison.OrdinalIgnoreCase)) dll = value;
                else if (key.Equals("termchar", StringComparison.OrdinalIgnoreCase))
                    stopOnLf = value.Equals("lf", StringComparison.OrdinalIgnoreCase)
                        ? true
                        : throw new TransportException($"visa://: termchar='{value}' is not supported (only 'lf')");
            }
        }
        return new VisaTransport(resource, dll, stopOnLf);
    }
}
