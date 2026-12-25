using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Agni.Web;

internal static class OutgoingTransport
{
    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";

    internal static SocketsHttpHandler Create(Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<IPAddress, int, CancellationToken, ValueTask<Stream>> dial, X509Certificate2? certificateAuthority, TimeProvider clock)
    {
        var chain = new X509ChainPolicy
        {
            DisableCertificateDownloads = true,
            RevocationMode = X509RevocationMode.NoCheck,
        };
        chain.ApplicationPolicy.Add(new Oid(ServerAuthentication));
        if (certificateAuthority is not null)
        {
            chain.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.CustomTrustStore.Add(certificateAuthority);
        }

        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            MaxResponseHeadersLength = 32,
            MaxResponseDrainSize = 0,
            PooledConnectionLifetime = TimeSpan.Zero,
            PooledConnectionIdleTimeout = TimeSpan.Zero,
            ActivityHeadersPropagator = null,
            SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = chain },
            ConnectCallback = (context, _) =>
            {
                if (!context.InitialRequestMessage.Options.TryGetValue(OutgoingConnection.Key, out OutgoingConnection? connection))
                {
                    return ValueTask.FromException<Stream>(new IOException("The request has no connection."));
                }

                chain.VerificationTime = clock.GetUtcNow().UtcDateTime;
                return connection.OpenAsync(context.DnsEndPoint, resolve, dial);
            },
        };
    }

    internal static async ValueTask<Stream> DialAsync(IPAddress address, int port, CancellationToken token)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), token).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
