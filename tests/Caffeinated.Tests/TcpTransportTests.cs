using System.Net;
using System.Net.Sockets;
using System.Text;
using Caffeinated.Core;
using Caffeinated.Drivers;

namespace Caffeinated.Tests;

public class TcpTransportTests
{
    /// <summary>
    /// A minimal SCPI-over-TCP responder, with the same shape as the LUMILOOP LSProbe TCP Server:
    /// line-terminated commands in, line-terminated replies out. It answers *IDN?, keeps
    /// the error queue clean, and returns a fixed field for the configured read command.
    /// </summary>
    private sealed class FakeScpiServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Thread _thread;
        private volatile bool _running = true;
        private volatile bool _dropNextFieldRead;
        private int _connections;
        public int Port { get; }
        public string FieldCommand { get; }
        public double FieldValue { get; }

        /// <summary>The next field read closes the connection and does not answer (the bridge exits in the middle of a query).</summary>
        public void DropNextFieldRead() => _dropNextFieldRead = true;
        public int Connections => Volatile.Read(ref _connections);

        public FakeScpiServer(string fieldCommand, double fieldValue)
        {
            FieldCommand = fieldCommand;
            FieldValue = fieldValue;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _thread = new Thread(Serve) { IsBackground = true };
            _thread.Start();
        }

        private void Serve()
        {
            // accept repeatedly: a device clear on TCP is a reconnect
            while (_running)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); } catch { return; }
                Interlocked.Increment(ref _connections);
                using (client) ServeClient(client);
            }
        }

        private void ServeClient(TcpClient client)
        {
            try
            {
                using var stream = client.GetStream();
                var sb = new StringBuilder();
                var buf = new byte[1];
                while (_running)
                {
                    int n;
                    try { n = stream.Read(buf, 0, 1); } catch { break; }
                    if (n == 0) break;
                    if (buf[0] != (byte)'\n') { if (buf[0] != (byte)'\r') sb.Append((char)buf[0]); continue; }

                    var cmd = sb.ToString().Trim();
                    sb.Clear();
                    if (_dropNextFieldRead && cmd.Equals(FieldCommand, StringComparison.OrdinalIgnoreCase))
                    {
                        _dropNextFieldRead = false;
                        return; // close with no answer
                    }
                    string reply =
                        cmd.StartsWith("SYST:ERR", StringComparison.OrdinalIgnoreCase) ? "0,\"No error\"" :
                        cmd.Equals("*IDN?", StringComparison.OrdinalIgnoreCase) ? "LUMILOOP,LSProbe 1.2,SN123,1.0" :
                        cmd.Equals(FieldCommand, StringComparison.OrdinalIgnoreCase) ? FieldValue.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) :
                        null!;
                    if (reply is null) continue; // setters get no reply
                    var bytes = Encoding.ASCII.GetBytes(reply + "\n");
                    stream.Write(bytes, 0, bytes.Length);
                }
            }
            catch { /* test server — ignore the exception */ }
        }

        public void Dispose() { _running = false; try { _listener.Stop(); } catch { } }
    }

    [Fact]
    public void Tcp_transport_round_trips_a_query()
    {
        using var server = new FakeScpiServer("*IDN?", 0);
        using var t = TransportFactory.Create($"tcp://127.0.0.1:{server.Port}");
        t.Open();
        Assert.True(t.IsOpen);
        Assert.StartsWith("LUMILOOP", t.Query("*IDN?", 2000));
    }

    [Fact]
    public void Tcp_transport_reports_a_clear_error_on_a_dead_port()
    {
        // nothing listens on this port -> a clean connect failure, not a hang
        using var t = TransportFactory.Create($"tcp://127.0.0.1:{TestPorts.Closed()}");
        Assert.Throws<TransportException>(() => t.Open());
    }

    [Fact]
    public void Lumiloop_shaped_probe_reads_field_over_tcp_via_the_configured_command()
    {
        using var server = new FakeScpiServer("FIELD:ALL?", 12.34);
        var profile = new DeviceProfile
        {
            Name = "LUMILOOP LSProbe",
            Class = DeviceClass.FieldProbe,
            Mode = DeviceMode.Physical,
            TransportUri = $"tcp://127.0.0.1:{server.Port}",
            // the read command of the LUMILOOP is a quirk, not code — set from its SCPI manual
            Quirks = { ["fieldReadCommand"] = "FIELD:ALL?", ["settleMs"] = "0" }
        };

        using var probe = new ScpiFieldProbe(profile, TransportFactory.Create(profile.TransportUri));
        probe.Connect();
        Assert.Equal(12.34, probe.ReadVm(), 3); // guarded read: value AND a clean error queue
    }

    [Fact]
    public void Field_probe_defaults_to_read_query_when_no_quirk()
    {
        using var server = new FakeScpiServer("READ?", 9.9);
        var profile = new DeviceProfile
        {
            Name = "generic probe", Class = DeviceClass.FieldProbe, Mode = DeviceMode.Physical,
            TransportUri = $"tcp://127.0.0.1:{server.Port}", Quirks = { ["settleMs"] = "0" }
        };
        using var probe = new ScpiFieldProbe(profile, TransportFactory.Create(profile.TransportUri));
        probe.Connect();
        Assert.Equal(9.9, probe.ReadVm(), 3);
    }

    [Fact]
    public void Peer_closing_mid_query_is_a_transport_error_never_an_empty_reply()
    {
        using var server = new FakeScpiServer("READ?", 9.9);
        using var t = TransportFactory.Create($"tcp://127.0.0.1:{server.Port}");
        t.Open();
        server.DropNextFieldRead();

        Assert.Throws<TransportException>(() => t.Query("READ?", 2000));
    }

    [Fact]
    public void Clear_on_tcp_reconnects_and_the_ladder_rides_through_a_dropped_bridge()
    {
        using var server = new FakeScpiServer("READ?", 9.9);
        var profile = new DeviceProfile
        {
            Name = "HI-6005 via caffeinated-probe", Class = DeviceClass.FieldProbe, Mode = DeviceMode.Physical,
            TransportUri = $"tcp://127.0.0.1:{server.Port}", Quirks = { ["settleMs"] = "0" }
        };
        using var probe = new ScpiFieldProbe(profile, TransportFactory.Create(profile.TransportUri));
        var events = new List<string>();
        probe.BusRecovery += (type, _) => events.Add(type);
        probe.Connect();

        server.DropNextFieldRead(); // the bridge drops the connection in the middle of a read
        Assert.Equal(9.9, probe.ReadVm(), 3); // device clear = reconnect, one retry, real value

        Assert.Equal(2, server.Connections);
        Assert.Equal(new[] { "bus.retry", "bus.recovered" }, events);
    }
}
