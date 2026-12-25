using System.Net;
using System.Net.Sockets;

namespace Agni.Web;

internal sealed class OutgoingConnection(TimeProvider clock, long started, TimeSpan timeout, CancellationToken token) : IDisposable
{
    internal static readonly HttpRequestOptionsKey<OutgoingConnection> Key = new("Agni.Web.OutgoingConnection");
    private readonly Lock gate = new();
    private Stream? stream;
    private bool opened;
    private bool ended;

    internal async ValueTask<Stream> OpenAsync(DnsEndPoint endpoint,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<IPAddress, int, CancellationToken, ValueTask<Stream>> dial)
    {
        lock (gate)
        {
            if (opened || ended)
            {
                throw new IOException("The transport tried to reopen the connection.");
            }

            opened = true;
        }

        Stream connected = await ConnectAsync(endpoint, resolve, dial).ConfigureAwait(false);
        lock (gate)
        {
            if (!ended)
            {
                stream = connected;
                return connected;
            }
        }

        await connected.DisposeAsync().ConfigureAwait(false);
        throw new IOException("The call ended before the connection opened.");
    }

    private async Task<Stream> ConnectAsync(DnsEndPoint endpoint,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<IPAddress, int, CancellationToken, ValueTask<Stream>> dial)
    {
        IPAddress[] addresses = IPAddress.TryParse(endpoint.Host, out IPAddress? literal)
            ? [literal]
            : await resolve(endpoint.Host, token).WaitAsync(token).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(static address => !PublicAddresses.Contains(address)))
        {
            throw new OutgoingCallException("The outgoing site resolved to an unusable address.", OutgoingFailure.Unreachable);
        }

        SocketException? lastError = null;
        for (int index = 0; index < addresses.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            TimeSpan remaining = timeout - clock.GetElapsedTime(started);
            int left = addresses.Length - index;
            TimeSpan share = left == 1 ? Timeout.InfiniteTimeSpan : remaining > TimeSpan.Zero ? remaining / left : TimeSpan.Zero;
            using var limit = new CancellationTokenSource(share, clock);
            using var stopped = CancellationTokenSource.CreateLinkedTokenSource(token, limit.Token);
            try
            {
                return await dial(addresses[index], endpoint.Port, stopped.Token).ConfigureAwait(false);
            }
            catch (SocketException error)
            {
                lastError = error;
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested && !token.IsCancellationRequested)
            {
                lastError = new SocketException((int)SocketError.TimedOut);
            }
        }

        throw lastError!;
    }

    public void Dispose()
    {
        Stream? open;
        lock (gate)
        {
            ended = true;
            open = stream;
        }

        open?.Dispose();
    }
}
