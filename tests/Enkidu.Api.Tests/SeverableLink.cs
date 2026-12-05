using System.Net;
using System.Net.Sockets;

namespace Enkidu.Api.Tests;

/// <summary>Sits between a client and the service so a test can cut the connection the way a network would.</summary>
internal sealed class SeverableLink : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Lock _gate = new();
    private readonly List<TcpClient> _open = [];
    private readonly int _servicePort;
    private bool _down;

    public SeverableLink(Uri service)
    {
        _servicePort = service.Port;
        _listener.Start();
        _ = AcceptAsync();
    }

    public Uri Address => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");

    /// <summary>Cuts every connection, and each new one as it arrives, until <see cref="Restore"/>.</summary>
    public void Sever()
    {
        lock (_gate)
        {
            _down = true;
            _open.ForEach(connection => connection.Dispose());
            _open.Clear();
        }
    }

    public void Restore()
    {
        lock (_gate)
        {
            _down = false;
        }
    }

    public void Dispose()
    {
        _listener.Stop();
        Sever();
    }

    private async Task AcceptAsync()
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync();
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            lock (_gate)
            {
                if (_down)
                {
                    client.Dispose();
                    continue;
                }

                var service = new TcpClient();
                service.Connect(IPAddress.Loopback, _servicePort);
                _open.AddRange([client, service]);
                _ = CopyAsync(client.GetStream(), service.GetStream(), client, service);
                _ = CopyAsync(service.GetStream(), client.GetStream(), client, service);
            }
        }
    }

    private static async Task CopyAsync(Stream from, Stream to, TcpClient client, TcpClient service)
    {
        try
        {
            await from.CopyToAsync(to);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }
        finally
        {
            client.Dispose();
            service.Dispose();
        }
    }
}
