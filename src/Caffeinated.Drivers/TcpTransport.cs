using System.Net.Sockets;
using System.Text;

namespace Caffeinated.Drivers;

/// <summary>
/// SCPI-over-TCP transport (design-plan §11.5): LAN/LXI instruments and, specifically,
/// the LUMILOOP LSProbe TCP Server (SCPI over TCP/IP). Line-terminated ASCII, one
/// command for each line. This is the same shape as VISA, thus the SCPI instruments use
/// it without a change. Transport identity stays configuration (tcp://host:port).
/// </summary>
public sealed class TcpTransport : ITransport
{
    private readonly string _host;
    private readonly int _port;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private readonly byte[] _readBuf = new byte[8192];

    public TcpTransport(string host, int port)
    {
        _host = host;
        _port = port;
    }

    public string Descriptor => $"tcp://{_host}:{_port}";
    public bool IsOpen => _client is { Connected: true };

    public void Open()
    {
        if (IsOpen) return;
        Close(); // a client that remained from a dropped connection
        var client = new TcpClient { NoDelay = true };
        bool connected;
        try
        {
            // bounded connect: an incorrect host times out, and a refused port faults quickly.
            // The two become one clear transport error, never a long hang or a raw socket throw
            connected = client.ConnectAsync(_host, _port).Wait(5000) && client.Connected;
        }
        catch (Exception ex)
        {
            var root = ex is AggregateException { InnerException: not null } agg ? agg.InnerException! : ex;
            client.Dispose();
            throw new TransportException($"tcp://{_host}:{_port}: {root.Message}");
        }
        if (!connected)
        {
            client.Dispose();
            throw new TransportException($"tcp://{_host}:{_port}: the program could not connect in 5 s");
        }
        _client = client;
        _stream = client.GetStream();
    }

    public void Close()
    {
        _stream?.Dispose();
        _client?.Close();
        _stream = null;
        _client = null;
    }

    public void Write(string command)
    {
        EnsureOpen();
        var bytes = Encoding.ASCII.GetBytes(command + "\n");
        try { _stream!.Write(bytes, 0, bytes.Length); }
        catch (IOException ex)
        {
            // the far end is not there now (the bridge process exited, or the cable was pulled): a bus-class failure
            throw new TransportException($"tcp://{_host}:{_port}: the program could not write — {ex.InnerException?.Message ?? ex.Message}");
        }
    }

    public string ReadLine(int timeoutMs)
    {
        EnsureOpen();
        _stream!.ReadTimeout = timeoutMs;
        var line = new List<byte>(64);
        try
        {
            // read until newline; SCPI replies are line-terminated
            while (true)
            {
                var n = _stream.Read(_readBuf, 0, 1);
                // the peer closed: an empty string must never look like a reply
                if (n == 0) throw new TransportException($"tcp://{_host}:{_port}: the instrument or the bridge closed the connection");
                var b = _readBuf[0];
                if (b == (byte)'\n') break;
                if (b != (byte)'\r') line.Add(b);
            }
        }
        catch (IOException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.TimedOut })
        {
            throw new TimeoutException($"tcp://{_host}:{_port}: no reply within {timeoutMs} ms");
        }
        catch (IOException ex)
        {
            throw new TransportException($"tcp://{_host}:{_port}: the program could not read — {ex.InnerException?.Message ?? ex.Message}");
        }
        return Decode(line.ToArray());
    }

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    /// <summary>
    /// UTF-8 if the bytes are valid UTF-8 (a LAN instrument can send its units in this way: ° is C2 B0). If not,
    /// one character for each byte as before. An ASCII reply reads the same in the two cases.
    /// </summary>
    private static string Decode(byte[] bytes)
    {
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }

    public string Query(string command, int timeoutMs)
    {
        Write(command);
        return ReadLine(timeoutMs);
    }

    /// <summary>
    /// TCP has no device clear, and after a receive timeout Winsock keeps the socket in an
    /// undefined state. Thus clear = drop and reconnect. That also discards any late reply
    /// and attaches again to a bridge (caffeinated-probe) that was restarted.
    /// </summary>
    public void Clear()
    {
        Close();
        Open();
    }

    public void Dispose() => Close();

    private void EnsureOpen()
    {
        if (!IsOpen) throw new TransportException($"Transport '{Descriptor}' is not open");
    }
}
