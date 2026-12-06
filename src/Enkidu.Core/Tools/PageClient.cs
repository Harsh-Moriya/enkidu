using System.Net;
using System.Net.Sockets;

namespace Enkidu.Core.Tools;

/// <summary>An address that was refused as not being on the internet.</summary>
internal sealed class RefusedAddressException(string host) : IOException($"{host} is not on the internet.");

/// <summary>An HTTP client for pages that models name, which must not be turned on this computer's own network.</summary>
internal static class PageClient
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <param name="allowed">Whether an address may be connected to.</param>
    public static HttpClient Create(Func<IPAddress, bool> allowed) => new(new SocketsHttpHandler
    {
        // Redirects are followed by the tool, which looks at each one.
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        UseCookies = false,
        // A proxy would be told the name and look it up for itself, out of reach of the check below.
        UseProxy = false,
        ConnectTimeout = ConnectTimeout,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = async (context, cancellationToken) =>
        {
            // The address that was checked is the one connected to, so that a name cannot answer differently the second time.
            var host = context.DnsEndPoint.Host;
            var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
            if (addresses.Length == 0 || !addresses.All(allowed))
            {
                throw new RefusedAddressException(host);
            }

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };
}
