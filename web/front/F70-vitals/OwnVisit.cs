using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using AgniWatch.Live;

namespace AgniWeb.Front;

internal sealed class OwnVisit : IAsyncDisposable
{
    private const string Closed = "the connection was closed";
    private const string NoConnection = "no connection";
    private static readonly TimeSpan LastVisit = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(8);

    private readonly HttpClient client;
    private readonly Vitals vitals;
    private readonly Func<long> answers;
    private readonly CancellationTokenSource stop = new();
    private readonly CancellationTokenSource resting = new();
    private readonly Task work;
    private long seen;

    public OwnVisit(int port, Vitals vitals, Func<long> answers, TimeSpan pause, CertificateWatch? certificates = null, int? originPort = null)
    {
        this.vitals = vitals;
        this.answers = answers;
        SocketsHttpHandler handler = new()
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.Zero,
            ConnectCallback = static (context, cancellationToken) => ConnectAsync(context.DnsEndPoint.Port, cancellationToken),
        };
        if (certificates is not null)
        {
            handler.SslOptions = TlsPolicy.ForOwnVisit(certificates);
        }

        client = new HttpClient(handler)
        {
            BaseAddress = new UriBuilder(certificates is null ? Uri.UriSchemeHttp : Uri.UriSchemeHttps, "localhost", port).Uri,
            Timeout = Longest,
            MaxResponseContentBufferSize = 4096,
        };
        if (originPort.HasValue)
        {
            client.DefaultRequestHeaders.Host = "localhost:" + originPort.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        work = RunAsync(pause, stop.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await resting.CancelAsync().ConfigureAwait(false);
        await work.WaitAsync(LastVisit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await stop.CancelAsync().ConfigureAwait(false);
        await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        client.Dispose();
        stop.Dispose();
        resting.Dispose();
    }

    private async Task RunAsync(TimeSpan pause, CancellationToken cancellationToken)
    {
        while (true)
        {
            long begin = Stopwatch.GetTimestamp();
            string problem = await VisitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            vitals.Meter.Step(LiveStep.OwnVisit, Stopwatch.GetElapsedTime(begin), refused: problem.Length > 0);
            long now = answers();
            if (problem != Closed || now > seen)
            {
                vitals.Visited(problem.Length == 0, problem != NoConnection, problem, otherProgress: now > seen);
            }

            seen = now;
            await Task.Delay(pause, resting.Token).ConfigureAwait(false);
        }
    }

    private async Task<string> VisitAsync(CancellationToken cancellationToken)
    {
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, Vitals.HealthPath);
            request.Headers.Add(Vitals.OwnHeader, vitals.OwnWord);
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? "" : $"status {(int)response.StatusCode}";
        }
        catch (HttpRequestException failed) when (failed.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            return "the HTTPS connection failed";
        }
        catch (HttpRequestException failed)
        {
            return failed.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused } ? NoConnection : Closed;
        }
        catch (OperationCanceledException)
        {
            return "no answer in time";
        }
    }

    private static async ValueTask<Stream> ConnectAsync(int port, CancellationToken cancellationToken)
    {
        Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
