using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Unicode;

namespace Agni.Web;

public sealed class Outgoing : IDisposable
{
    private readonly HashSet<Uri> sites;
    private readonly TimeProvider clock;
    private readonly TimeSpan timeout;
    private readonly int maxAnswerBytes;
    private readonly HttpMessageInvoker transport;
    private readonly SemaphoreSlim slots = new(20);

    public Outgoing(IEnumerable<string> sites, TimeProvider? timeProvider = null, TimeSpan? timeout = null,
        int maxAnswerBytes = 1_000_000, X509Certificate2? certificateAuthority = null)
        : this(sites, timeProvider ?? TimeProvider.System, timeout ?? TimeSpan.FromSeconds(10), maxAnswerBytes,
            Dns.GetHostAddressesAsync, OutgoingTransport.DialAsync, certificateAuthority)
    {
    }

    internal Outgoing(IEnumerable<string> sites, TimeProvider clock, TimeSpan timeout, int maxAnswerBytes,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<IPAddress, int, CancellationToken, ValueTask<Stream>> dial, X509Certificate2? certificateAuthority = null)
        : this(sites, clock, timeout, maxAnswerBytes, OutgoingTransport.Create(resolve, dial, certificateAuthority, clock))
    {
    }

    internal Outgoing(IEnumerable<string> sites, TimeProvider clock, TimeSpan timeout, int maxAnswerBytes,
        HttpMessageHandler handler)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAnswerBytes);
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        this.sites = sites.Select(OutgoingAddress.Origin).ToHashSet();
        this.clock = clock;
        this.timeout = timeout;
        this.maxAnswerBytes = maxAnswerBytes;
        transport = new HttpMessageInvoker(handler);
    }

    public static bool IsPublicAddress(IPAddress address) => PublicAddresses.Contains(address);

    public async Task<JsonElement> SendAsync(HttpMethod method, string site, IEnumerable<string> path,
        IEnumerable<KeyValuePair<string, string>>? query, OutgoingSecret? bearer, JsonElement? body,
        CancellationToken cancellationToken)
    {
        Uri origin;
        try
        {
            origin = OutgoingAddress.Origin(site);
        }
        catch (ArgumentException)
        {
            throw new OutgoingCallException("The outgoing site is not listed.", OutgoingFailure.NotListed);
        }

        if (!sites.Contains(origin))
        {
            throw new OutgoingCallException("The outgoing site is not listed.", OutgoingFailure.NotListed);
        }

        Uri address = OutgoingAddress.Build(origin, path, query);
        long started = clock.GetTimestamp();
        using var deadline = new CancellationTokenSource(timeout, clock);
        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        CancellationToken token = stopped.Token;
        bool entered = false;
        try
        {
            await slots.WaitAsync(token).ConfigureAwait(false);
            entered = true;
            bool retry = method == HttpMethod.Get;
            while (true)
            {
                using var connection = new OutgoingConnection(clock, started, timeout, token);
                using var request = new HttpRequestMessage(method, address)
                {
                    Version = HttpVersion.Version11,
                    VersionPolicy = HttpVersionPolicy.RequestVersionExact,
                };
                request.Options.Set(OutgoingConnection.Key, connection);
                request.Headers.ConnectionClose = true;
                request.Headers.Authorization = bearer?.Authorization();
                if (body is JsonElement json)
                {
                    request.Content = new StringContent(json.GetRawText(), new MediaTypeHeaderValue("application/json"));
                }

                try
                {
                    using HttpResponseMessage response = await transport.SendAsync(request, token).ConfigureAwait(false);
                    if (!retry || (int)response.StatusCode is < 500 or > 599)
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            throw new OutgoingCallException("The outgoing service returned an unsuccessful status.", OutgoingFailure.Status, (int)response.StatusCode);
                        }

                        return await ReadAsync(response.Content, token).ConfigureAwait(false);
                    }
                }
                catch (HttpRequestException error) when (retry && error.InnerException is SocketException)
                {
                }

                retry = false;
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(40, 121)), clock, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new OutgoingCallException("The outgoing call timed out.", OutgoingFailure.TimedOut);
        }
        catch (HttpRequestException error) when (error.InnerException is OutgoingCallException)
        {
            throw new OutgoingCallException("The outgoing site resolved to an unusable address.", OutgoingFailure.Unreachable);
        }
        catch (Exception error) when (error is IOException or HttpRequestException or SocketException or JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw deadline.IsCancellationRequested
                ? new OutgoingCallException("The outgoing call timed out.", OutgoingFailure.TimedOut)
                : new OutgoingCallException("The outgoing call failed.", error is JsonException ? OutgoingFailure.BadAnswer : OutgoingFailure.Unreachable);
        }
        finally
        {
            if (entered)
            {
                slots.Release();
            }
        }
    }

    private async Task<JsonElement> ReadAsync(HttpContent content, CancellationToken token)
    {
        if (content.Headers.ContentLength > maxAnswerBytes)
        {
            throw new OutgoingCallException("The outgoing answer is too large.", OutgoingFailure.BadAnswer);
        }

        await using Stream input = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] part = new byte[16384];
        int size;
        while ((size = await input.ReadAsync(part.AsMemory(0, (int)Math.Min(part.Length,
            (long)maxAnswerBytes - buffer.Length + 1)), token).ConfigureAwait(false)) != 0)
        {
            if (size > maxAnswerBytes - buffer.Length)
            {
                throw new OutgoingCallException("The outgoing answer is too large.", OutgoingFailure.BadAnswer);
            }

            buffer.Write(part, 0, size);
        }

        if (buffer.Length == 0)
        {
            return default;
        }

        token.ThrowIfCancellationRequested();
        if (!Utf8.IsValid(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)))
        {
            throw new OutgoingCallException("The outgoing answer is not UTF-8 text.", OutgoingFailure.BadAnswer);
        }

        using var document = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
        return document.RootElement.Clone();
    }

    public void Dispose()
    {
        transport.Dispose();
        slots.Dispose();
    }
}
