using System.Net;
using System.Net.Sockets;

namespace Caffeinated.Tests;

/// <summary>Ports for tests, found at run time. A port is never a well-known number that some service can listen on (roadmap T-5).</summary>
internal static class TestPorts
{
    /// <summary>A loopback port that was free a moment ago and that nothing listens on. The method binds it, reads it and releases it.</summary>
    public static int Closed()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
