using System.Buffers;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public enum DeliveryStatus
{
    Idle,
    Limited,
    Uncertain,
    Sent,
    DefinitelyNotSent,
}

public sealed class AccountDelivery : IDisposable
{
    private readonly HttpClient client;
    private readonly Dispatcher dispatcher;
    private readonly MailOutbox<Attempt> outbox;
    private bool disposed;

    internal AccountDelivery(RowProvider provider, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> commands,
        Uri endpoint, int maximumAttempts, int perMinute, TimeProvider time, X509Certificate2 clientCertificate,
        X509Certificate2 serviceCertificate, bool localhostTest = false)
        : this(provider, open, commands, endpoint, maximumAttempts, perMinute, time, null,
            OperatorOptions(endpoint, clientCertificate, serviceCertificate, localhostTest))
    {
    }

    internal AccountDelivery(RowProvider provider, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> commands,
        Uri endpoint, int maximumAttempts, int perMinute, TimeProvider time, byte[]? localhostCertificate = null)
        : this(provider, open, commands, endpoint, maximumAttempts, perMinute, time, localhostCertificate, null)
    {
    }

    private AccountDelivery(RowProvider provider, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> commands,
        Uri endpoint, int maximumAttempts, int perMinute, TimeProvider time, byte[]? localhostCertificate, SslClientAuthenticationOptions? mutual)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumAttempts);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps || endpoint.Host.Length == 0
            || endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.Port <= 0 || !endpoint.IsWellFormedOriginalString())
        {
            throw new ArgumentException("Use an HTTPS delivery address without a user name, password or fragment.", nameof(endpoint));
        }

        if (localhostCertificate is not null && (endpoint.Host != "localhost" || localhostCertificate.Length == 0))
        {
            throw new ArgumentException("A test certificate is only for localhost.", nameof(localhostCertificate));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(perMinute);
        client = CreateClient(endpoint, localhostCertificate, mutual);
        dispatcher = new Dispatcher(provider, open, commands, maximumAttempts, perMinute, client, time);
        outbox = new MailOutbox<Attempt>(dispatcher, dispatcher, maximumAttempts);
    }

    public async Task<DeliveryStatus> TrySendAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (await dispatcher.PendingAsync(cancellationToken).ConfigureAwait(false) is not { } attempt)
            {
                return DeliveryStatus.Idle;
            }

            MailState? state = await outbox.TrySendAsync(attempt, attempt.Number, cancellationToken).ConfigureAwait(false);
            return state switch
            {
                null => DeliveryStatus.Idle,
                MailState.Limited => DeliveryStatus.Limited,
                MailState.Sent => DeliveryStatus.Sent,
                MailState.DefinitelyNotSent => DeliveryStatus.DefinitelyNotSent,
                _ => DeliveryStatus.Uncertain,
            };
        }
        catch (Exception problem) when (problem is DbException or InvalidDataException or InvalidCastException
            or IOException or HttpRequestException or OperationCanceledException or TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return DeliveryStatus.Uncertain;
        }
    }

    public void Dispose()
    {
        disposed = true;
        client.Dispose();
    }

    private static SslClientAuthenticationOptions OperatorOptions(Uri endpoint, X509Certificate2 clientCertificate,
        X509Certificate2 serviceCertificate, bool localhostTest)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(clientCertificate);
        ArgumentNullException.ThrowIfNull(serviceCertificate);
        if (!endpoint.IsAbsoluteUri || (localhostTest && endpoint.Host != "localhost"))
        {
            throw new ArgumentException("Use an absolute delivery address. Test certificates are only for localhost.", nameof(endpoint));
        }

        using AsymmetricAlgorithm? key = (AsymmetricAlgorithm?)clientCertificate.GetRSAPrivateKey() ?? clientCertificate.GetECDsaPrivateKey();
        if (key is null || !Permits(clientCertificate, "1.3.6.1.5.5.7.3.2"))
        {
            throw new ArgumentException("Use a current TLS client certificate with its private signing key.", nameof(clientCertificate));
        }

        if (!Permits(serviceCertificate, "1.3.6.1.5.5.7.3.1")
            || !serviceCertificate.MatchesHostname(endpoint.IdnHost, allowWildcards: true, allowCommonName: false))
        {
            throw new ArgumentException("Use a current TLS server certificate for the delivery address.", nameof(serviceCertificate));
        }

        byte[] expected = serviceCertificate.RawData;
        return new SslClientAuthenticationOptions
        {
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            AllowTlsResume = false,
            AllowRenegotiation = false,
            ClientCertificates = [clientCertificate],
            CertificateChainPolicy = localhostTest ? new X509ChainPolicy { DisableCertificateDownloads = true } : null,
            RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                (errors == SslPolicyErrors.None || localhostTest && errors == SslPolicyErrors.RemoteCertificateChainErrors)
                && certificate is X509Certificate2 peer && peer.RawDataMemory.Span.SequenceEqual(expected)
                && Current(peer) && Current(clientCertificate),
        };
    }

    private static bool Current(X509Certificate2 certificate)
    {
        DateTime now = DateTime.UtcNow;
        return certificate.NotBefore.ToUniversalTime() <= now && now < certificate.NotAfter.ToUniversalTime();
    }

    private static bool Permits(X509Certificate2 certificate, string purpose) =>
        Current(certificate)
        && !certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(static value => value.CertificateAuthority)
        && !certificate.Extensions.OfType<X509KeyUsageExtension>().Any(static value => !value.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature))
        && certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(value => value.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == purpose));

    private static HttpClient CreateClient(Uri endpoint, byte[]? localhostCertificate, SslClientAuthenticationOptions? mutual)
    {
        SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ActivityHeadersPropagator = null,
            MaxResponseHeadersLength = 16,
            MaxResponseDrainSize = 0,
            PooledConnectionLifetime = TimeSpan.Zero,
        };
        if (mutual is not null)
        {
            handler.SslOptions = mutual;
            handler.PlaintextStreamFilter = static (context, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return context.PlaintextStream is SslStream { IsMutuallyAuthenticated: true }
                    ? ValueTask.FromResult(context.PlaintextStream)
                    : ValueTask.FromException<Stream>(new HttpRequestException("The delivery service must authenticate the client certificate."));
            };
        }
        else if (localhostCertificate is not null)
        {
            byte[] expected = [.. localhostCertificate];
            handler.SslOptions.AllowTlsResume = false;
            handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy { DisableCertificateDownloads = true };
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None
                && certificate is X509Certificate2 peer && peer.RawDataMemory.Span.SequenceEqual(expected)
                && peer.NotBefore.ToUniversalTime() <= DateTime.UtcNow && DateTime.UtcNow < peer.NotAfter.ToUniversalTime();
        }

        return new HttpClient(handler) { BaseAddress = endpoint, Timeout = TimeSpan.FromSeconds(30) };
    }

    private readonly record struct Attempt(string EventId, int Number);

    private sealed class Dispatcher(RowProvider provider, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> commands,
        int maximumAttempts, int perMinute, HttpClient client, TimeProvider time) : IMailStore<Attempt>, IEncryptedMailDelivery<Attempt>
    {
        private readonly NoticeSweep sweep = new(time);

        private DbCommand Prepare(DbConnection db, string name, params object[] values) =>
            DatabaseCommands.Prepare(db, null, provider, commands[name], values);

        internal async Task<Attempt?> PendingAsync(CancellationToken cancellationToken)
        {
            await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
            if (sweep.TryBegin())
            {
                int removed = 0;
                try
                {
                    await using DbCommand prune = Prepare(db, "notice-prune");
                    removed = await prune.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    if (removed is < 0 or > NoticeSweep.BatchSize)
                    {
                        throw new InvalidDataException("Unexpected notice cleanup count.");
                    }
                }
                finally
                {
                    sweep.Complete(removed);
                }
            }

            await using DbCommand pending = Prepare(db, "pending", (long)maximumAttempts);
            await using DbDataReader reader = await pending.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            string id = await ColumnReader.ReadTextAsync(reader, 0, 32, 32, cancellationToken).ConfigureAwait(false);
            long attempts = await reader.GetFieldValueAsync<object>(1, cancellationToken).ConfigureAwait(false) switch
            {
                long count => count,
                int count => count,
                short count => count,
                _ => -1,
            };
            if (!Guid.TryParseExact(id, "N", out _) || id.Length != 32 || attempts < 0 || attempts >= maximumAttempts
                || await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidDataException("The pending notice is invalid.");
            }

            return new Attempt(id, (int)attempts + 1);
        }

        public async Task<MailClaim> TryClaimAsync(Attempt id, int attempt, CancellationToken cancellationToken)
        {
            await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
            await using DbTransaction tx = await db.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using DbCommand claim = DatabaseCommands.Prepare(db, tx, provider, commands["claim"], [id.EventId, attempt - 1L]);
            if (await claim.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                return MailClaim.Unavailable;
            }

            await using DbCommand slot = DatabaseCommands.Prepare(db, tx, provider, commands["notice-slot"], [(long)perMinute]);
            if (await slot.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                return MailClaim.Limited;
            }

            cancellationToken.ThrowIfCancellationRequested();
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return MailClaim.Claimed;
        }

        public Task<bool> RecordAsync(Attempt id, int attempt, MailState result, CancellationToken cancellationToken)
        {
            long? acceptedAt = result switch
            {
                MailState.Sent => time.GetUtcNow().ToUnixTimeMilliseconds(),
                MailState.DefinitelyNotSent => null,
                _ => throw new InvalidOperationException("Unknown notice state."),
            };
            return ReviewedNoticeService.RecordAsync(provider, open, commands, id.EventId, attempt, acceptedAt, cancellationToken);
        }

        public async Task<MailState> SendAsync(Attempt id, CancellationToken cancellationToken)
        {
            if (await BodyAsync(id, cancellationToken).ConfigureAwait(false) is not { } body)
            {
                return MailState.DefinitelyNotSent;
            }

            using HttpRequestMessage request = new(HttpMethod.Post, client.BaseAddress)
            {
                Content = new ReadOnlyMemoryContent(body),
            };
            request.Content.Headers.ContentType = new("application/json");
            request.Headers.Add("Idempotency-Key", id.EventId);
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? MailState.Sent : MailState.Uncertain;
        }

        private async Task<ReadOnlyMemory<byte>?> BodyAsync(Attempt id, CancellationToken cancellationToken)
        {
            await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
            await using DbCommand recipient = Prepare(db, "recipient", id.EventId, (long)id.Number);
            await using DbDataReader reader = await recipient.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            long person = await reader.GetFieldValueAsync<long>(0, cancellationToken).ConfigureAwait(false);
            if (person <= 0 || await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            string address = await ColumnReader.ReadTextAsync(reader, 1, 320, 1280, cancellationToken).ConfigureAwait(false);
            string kind = await ColumnReader.ReadTextAsync(reader, 2, 32, 32, cancellationToken).ConfigureAwait(false);
            string account = person.ToString(CultureInfo.InvariantCulture);
            StoredRecipientResult selected = StoredRecipient.Select(account, [new(account, address)]);
            if (!selected.IsSelected || kind is not ("new-browser" or "device-added" or "device-removed"
                or "recovery-requested" or "recovery-cancelled" or "recovery-handover")
                || await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            ArrayBufferWriter<byte> buffer = new();
            using Utf8JsonWriter writer = new(buffer);
            writer.WriteStartObject();
            writer.WriteString("event_id", id.EventId);
            writer.WriteString("event_kind", kind);
            writer.WriteString("recipient", selected.Address);
            writer.WriteEndObject();
            writer.Flush();
            return buffer.WrittenCount <= 4096 ? buffer.WrittenMemory : null;
        }
    }
}
