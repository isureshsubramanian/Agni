using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using Agni.Observability;

namespace Agni.Vault;

public sealed class ServiceCheck : IDisposable
{
    private static readonly OperationMeasurements? Measurements = OperationMeasurements.Create(static () =>
    {
        var meter = new Meter("Agni.Vault");
        return new("vault.check", meter.CreateCounter<long>("agni.vault.checks", "{check}"),
            meter.CreateHistogram<double>("agni.vault.duration", "s"), new ActivitySource("Agni.Vault"),
            VaultEvents.Log, VaultEvents.Log.CheckCompleted);
    });

    private readonly string operation;
    private readonly Uri target;
    private readonly ICredentialSource source;
    private readonly HttpClient receiver;

    internal ServiceCheck(string operation, Uri target, ICredentialSource source, HttpClient receiver)
    {
        this.operation = operation;
        this.target = target;
        this.source = source;
        this.receiver = receiver;
    }

    public static ServiceCheck ForStashr(string operation, Uri service, Uri vault, string entry, string readToken)
    {
        Validate(operation, service, vault, entry, readToken);
        return new(operation, service, new StashrSource(vault, entry, readToken, Client()), Client());
    }

    internal static void Validate(string operation, Uri service, Uri vault, string entry, string readToken)
    {
        if (!Segment(operation) || !Https(service) || !Https(vault) || vault.AbsolutePath != "/"
            || service.Authority.Equals(vault.Authority, StringComparison.OrdinalIgnoreCase)
            || entry is not { Length: > 0 and <= 256 } || !entry.Split('/').All(Segment)
            || readToken is not { Length: > 0 and <= 4096 } || readToken.Any(c => c is < '!' or > '~'))
        {
            throw new ArgumentException("Invalid private service check settings.");
        }
    }

    private static bool Segment(string value) => value is { Length: > 0 and <= 64 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool Https(Uri address) => address is { IsAbsoluteUri: true, Scheme: "https", Port: > 0 }
        && address.OriginalString.Length <= 2048 && address.UserInfo.Length == 0
        && address.Query.Length == 0 && address.Fragment.Length == 0
        && address.IsWellFormedOriginalString();

    internal static SocketsHttpHandler Transport() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ActivityHeadersPropagator = null,
        MaxResponseHeadersLength = 16,
        MaxResponseDrainSize = 0,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    };

    private static HttpClient Client() => new(Transport());

    public async Task<bool> IsAvailableAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var measurement = Measurements?.Begin(OperationOutcome.Unavailable);
        try
        {
            if (!string.Equals(name, operation, StringComparison.Ordinal))
            {
                measurement?.Finish(OperationOutcome.Refused);
                return false;
            }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            using var request = new HttpRequestMessage(HttpMethod.Get, target);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            if (!await source.AuthorizeAsync(request, limit.Token).ConfigureAwait(false))
            {
                return false;
            }

            measurement?.Trace?.AddEvent(new ActivityEvent("credential.ready"));
            limit.Token.ThrowIfCancellationRequested();
            using var response = await receiver.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token)
                .ConfigureAwait(false);
            limit.Token.ThrowIfCancellationRequested();
            measurement?.Trace?.AddEvent(new ActivityEvent("service.replied"));
            if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent)
            {
                measurement?.Finish(OperationOutcome.Available);
                return true;
            }

            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            measurement?.Finish(OperationOutcome.Cancelled);
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    public void Dispose()
    {
        receiver.Dispose();
        source.Dispose();
    }
}

internal interface ICredentialSource : IDisposable
{
    Task<bool> AuthorizeAsync(HttpRequestMessage request, CancellationToken cancellationToken);
}
