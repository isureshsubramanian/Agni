using System.Net;
using System.Net.Sockets;

namespace AgniWeb.Front;

internal static class OutsideTransport
{
    internal static SocketsHttpHandler Create(Uri resource, Func<IPAddress, bool> approvedNetwork, TimeSpan budget) =>
        new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            MaxResponseHeadersLength = 16,
            MaxResponseDrainSize = 0,
            PooledConnectionLifetime = TimeSpan.Zero,
            ConnectTimeout = budget,
            ActivityHeadersPropagator = null,
            ConnectCallback = (context, token) => ConnectAsync(context.DnsEndPoint, resource, approvedNetwork, token)
        };

    private static async ValueTask<Stream> ConnectAsync(DnsEndPoint endpoint, Uri resource,
        Func<IPAddress, bool> approvedNetwork, CancellationToken cancellationToken)
    {
        if (endpoint.Host != resource.IdnHost || endpoint.Port != resource.Port)
        {
            throw new HttpRequestException();
        }

        IPAddress[] resolved = await Dns.GetHostAddressesAsync(endpoint.Host, cancellationToken).ConfigureAwait(false);
        var addresses = DestinationSet.Freeze(resolved, address => ExternalAddress.Permitted(address) && approvedNetwork(address),
            64, cancellationToken) ?? throw new HttpRequestException();
        IPAddress target = addresses[0];
        Socket socket = new(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(target, endpoint.Port), cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
