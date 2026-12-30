using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AgniWatch;

namespace AgniWeb.Front;

public sealed class ReviewedCall : IDisposable
{
    private readonly CallPolicy policy;
    private readonly CallLimits limits;
    private readonly Uri resource;
    private readonly HttpClient client;
    private readonly ServicePause pause;
    private readonly SemaphoreSlim capacity;
    private readonly IEventLog history;
    private readonly TimeProvider clock;

    private ReviewedCall(CallPolicy policy, Uri resource, CallLimits limits, HttpMessageHandler transport,
        IEventLog history, TimeProvider clock)
    {
        this.policy = policy;
        this.limits = limits;
        this.resource = resource;
        this.history = history;
        this.clock = clock;
        client = new(transport) { Timeout = Timeout.InfiniteTimeSpan };
        pause = new(clock, limits.Failures, limits.Pause);
        capacity = new(limits.Concurrent, limits.Concurrent);
    }

    internal static ReviewedCall? Open(CallPolicy requested, CallPolicy approved, CallLimits limits,
        Func<IPAddress, bool> approvedNetwork, IEventLog history)
    {
        ArgumentNullException.ThrowIfNull(approvedNetwork);
        return Bind(requested, approved, limits, history, TimeProvider.System,
            uri => OutsideTransport.Create(uri, approvedNetwork, limits.Timeout));
    }

    internal static ReviewedCall? Bind(CallPolicy requested, CallPolicy approved, CallLimits limits, IEventLog history,
        TimeProvider clock, Func<Uri, HttpMessageHandler> create)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(history);
        return limits.Valid && requested.Snapshot(approved) is { } policy && policy.Resource() is { } resource
            ? new(policy, resource, limits, create(resource), history, clock) : null;
    }

    internal bool Matches(CallPolicy expected, IEventLog log) =>
        ReferenceEquals(history, log) && policy.Snapshot(expected) is not null;

    public async Task<CallResult> SendAsync(ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (body.Length > policy.MaximumInputBytes || !await capacity.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return new(CallState.Unavailable);
        }

        try
        {
            if (DataCheck.CheckTaken(body, policy.Takes) is not { Refusal: null } input)
            {
                return new(CallState.Unavailable);
            }

            using var permit = pause.TryBegin();
            if (permit is null)
            {
                return new(CallState.Unavailable);
            }

            return await AttemptAsync(Encoding.UTF8.GetBytes(input.Clean), permit, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            capacity.Release();
        }
    }

    private async Task<CallResult> AttemptAsync(byte[] bytes, ServicePause.Lease permit, CancellationToken cancellationToken)
    {
        bool read = policy.Method == "GET";
        string? number = policy.HonorsRequestNumber ? Guid.NewGuid().ToString("N") : null;
        long start = clock.GetTimestamp();
        using CancellationTokenSource deadline = new(limits.Timeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        CancellationToken stop = linked.Token;
        bool sent = false;
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                stop.ThrowIfCancellationRequested();
                if (!read && !history.CanWrite)
                {
                    return new(sent ? CallState.Uncertain : CallState.Unavailable);
                }

                TimeSpan? hint = null;
                try
                {
                    using var request = Request(bytes, number);
                    sent = true;
                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        string? clean = await CallResponse.CheckAsync(response.Content, policy, stop).ConfigureAwait(false);
                        stop.ThrowIfCancellationRequested();
                        if (clean is not null)
                        {
                            permit.Success();
                            return new(CallState.Complete, clean);
                        }

                        break;
                    }

                    if ((int)response.StatusCode is not (408 or 429 or 502 or 503 or 504)
                        || !CallResponse.RetryAfter(response.Headers, clock.GetUtcNow(), out hint))
                    {
                        break;
                    }
                }
                catch (HttpRequestException problem) when (problem.HttpRequestError is HttpRequestError.ConnectionError
                    or HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded)
                {
                    stop.ThrowIfCancellationRequested();
                }

                if (CallRetry.Delay(read || number is not null, true, attempt, limits.Retries, clock.GetElapsedTime(start),
                    limits.Timeout, limits.Delay, hint) is not { } delay)
                {
                    break;
                }

                await Task.Delay(delay, clock, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (read || !sent)
            {
                throw;
            }

            return new(CallState.Uncertain);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        permit.Failure();
        return new(read || !sent ? CallState.Unavailable : CallState.Uncertain);
    }

    private HttpRequestMessage Request(byte[] bytes, string? number)
    {
        HttpRequestMessage request = new(new HttpMethod(policy.Method), resource)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        if (number is not null)
        {
            request.Headers.Add("Idempotency-Key", number);
        }

        if (bytes.Length != 0)
        {
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json", "utf-8");
        }

        return request;
    }

    public void Dispose()
    {
        client.Dispose();
        capacity.Dispose();
    }
}
