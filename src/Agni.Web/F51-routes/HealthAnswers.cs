using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Agni.Runtime;
using Microsoft.AspNetCore.Http;

namespace Agni.Web;

internal sealed class HealthAnswers
{
    public const string Live = "/health/live";

    public const string Ready = "/health/ready";

    public const string Good = "ok";

    public const string Bad = "not ready";

    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan Kept = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly Func<CancellationToken, Task<bool>>? _reach;
    private readonly IRequestLog _log;
    private readonly TimeProvider _clock;
    private Task<bool>? _asking;
    private long _asked;

    public HealthAnswers(Func<CancellationToken, Task<bool>>? reach, IRequestLog log, TimeProvider clock)
    {
        _reach = reach;
        _log = log;
        _clock = clock;
    }

    public static IReadOnlyList<string> Addresses { get; } = [Live, Ready];

    public int Questions { get; private set; }

    public static HealthAnswers For(object? database, IRequestLog log, TimeProvider clock) =>
        new(database is AgniDatabase reached ? reached.ReachesAsync : null, log, clock);

    public static bool Handles(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string path = context.Request.Path.Value ?? string.Empty;
        return (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
            && context.Request.ContentLength is null or 0 && context.Request.Headers.TransferEncoding.Count == 0
            && (string.Equals(path, Live, StringComparison.Ordinal) || string.Equals(path, Ready, StringComparison.Ordinal));
    }

    public async Task AnswerAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        long began = Stopwatch.GetTimestamp();
        bool ready = true;
        bool first = false;
        if (string.Equals(context.Request.Path.Value, Ready, StringComparison.Ordinal))
        {
            (ready, first) = await ReachesAsync(context.RequestAborted).ConfigureAwait(false);
            if (context.RequestAborted.IsCancellationRequested)
            {
                return;
            }
        }

        HttpResponse response = context.Response;
        response.StatusCode = ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable;
        SafeHeaders.Add(response.Headers);
        response.ContentType = "text/plain; charset=utf-8";
        byte[] text = Encoding.UTF8.GetBytes(ready ? Good : Bad);
        response.ContentLength = text.Length;
        if (!ready && first)
        {
            _log.Write(new RequestLogLine(_clock.GetUtcNow(), "request", "GET " + Ready, StatusCodes.Status503ServiceUnavailable,
                Stopwatch.GetElapsedTime(began).TotalMilliseconds, Convert.ToHexString(RandomNumberGenerator.GetBytes(8)), null, "not-ready", string.Empty));
        }

        if (HttpMethods.IsHead(context.Request.Method))
        {
            return;
        }

        try
        {
            await response.Body.WriteAsync(text, context.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is IOException or OperationCanceledException)
        {
            context.Abort();
        }
    }

    private async Task<(bool Ready, bool First)> ReachesAsync(CancellationToken cancellationToken)
    {
        if (_reach is null)
        {
            return (true, false);
        }

        bool first = false;
        Task<bool> asking;
        lock (_gate)
        {
            if (_asking is null || _asking.IsCompleted && _clock.GetElapsedTime(_asked) >= Kept)
            {
                Questions++;
                _asked = _clock.GetTimestamp();
                first = true;
                _asking = AskOnceAsync(_reach);
            }

            asking = _asking;
        }

        try
        {
            return (await asking.WaitAsync(Patience, _clock, cancellationToken).ConfigureAwait(false), first);
        }
        catch (Exception problem) when (problem is TimeoutException or OperationCanceledException)
        {
            return (false, first);
        }
    }

    private async Task<bool> AskOnceAsync(Func<CancellationToken, Task<bool>> reach)
    {
        using var limit = new CancellationTokenSource(Patience, _clock);
        try
        {
            return await reach(limit.Token).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is not OutOfMemoryException)
        {
            return false;
        }
    }
}
