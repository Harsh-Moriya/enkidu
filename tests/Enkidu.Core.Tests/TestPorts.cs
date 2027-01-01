using System.Net;
using System.Net.Sockets;

namespace Enkidu.Core.Tests;

/// <summary>
/// Ports for tests that run at the same time. A port taken by binding to 0 and letting go can be handed to the next caller
/// at once, or to the source side of a connection before a service gets to bind it, so these come from a range below the
/// ones systems give out for that. Each is handed out only once: a name in the system claims it, which also keeps the other
/// test programs running beside this one off it until this one ends.
/// </summary>
internal static class TestPorts
{
    private static readonly List<Mutex> Claimed = [];
    private static int _next = Random.Shared.Next(20000, 28000);

    public static int Next()
    {
        lock (Claimed)
        {
            while (true)
            {
                var port = _next++;
                if (_next >= 30000)
                {
                    _next = 20000;
                }

                var claim = new Mutex(false, $"enkidu-test-port-{port}", out var unclaimed);
                try
                {
                    if (unclaimed)
                    {
                        using var probe = new TcpListener(IPAddress.Loopback, port);
                        probe.Start();
                        Claimed.Add(claim);
                        return port;
                    }
                }
                catch (SocketException)
                {
                }

                claim.Dispose();
            }
        }
    }
}
