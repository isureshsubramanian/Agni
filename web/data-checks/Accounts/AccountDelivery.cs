using System.Buffers;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Net.Security;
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
    private readonly MessageLimit limit;
    private readonly Dispatcher dispatcher;
    private readonly MailOutbox<Attempt> outbox;
    private bool disposed;

    internal AccountDelivery(RowProvider provider, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> commands,
        Uri endpoint, int maximumAttempts, int perMinute, TimeProvider time)
        : this(provider, open, commands, endpoint, maximumAttempts, perMinute, time, null)
    {
    }

    internal AccountDelivery(RowProvider provider, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> commands,
        Uri endpoint, int maximumAttempts, int perMinute, TimeProvider time, byte[]? localhostCertificate)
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

        limit = new MessageLimit(perMinute, TimeSpan.FromMinutes(1), time);
        client = CreateClient(endpoint, localhostCertificate);
        dispatcher = new Dispatcher(provider, open, commands, maximumAttempts, client, time);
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

            if (!limit.TryAcquire())
            {
                return DeliveryStatus.Limited;
            }

            MailState? state = await outbox.TrySendAsync(attempt, attempt.Number, cancellationToken).ConfigureAwait(false);
            return state switch
            {
                null => DeliveryStatus.Idle,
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

    private static HttpClient CreateClient(Uri endpoint, byte[]? localhostCertificate)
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
        if (localhostCertificate is not null)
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
        int maximumAttempts, HttpClient client, TimeProvider time) : IMailStore<Attempt>, IEncryptedMailDelivery<Attempt>
    {
        private DbCommand Prepare(DbConnection db, string name, params object[] values) =>
            DatabaseCommands.Prepare(db, null, provider, commands[name], values);

        internal async Task<Attempt?> PendingAsync(CancellationToken cancellationToken)
        {
            await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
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

        public async Task<bool> TryChangeAsync(Attempt id, MailProgress expected, MailProgress next, CancellationToken cancellationToken)
        {
            if (next.State == MailState.Sent)
            {
                return await RecordSentAsync(id, expected.Attempts, cancellationToken).ConfigureAwait(false);
            }

            await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
            await using DbCommand command = next.State switch
            {
                MailState.Uncertain => Prepare(db, "claim", id.EventId, (long)expected.Attempts),
                MailState.DefinitelyNotSent => Prepare(db, "outcome", 0L, id.EventId, (long)expected.Attempts),
                _ => throw new InvalidOperationException("Unknown notice state."),
            };
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        }

        private async Task<bool> RecordSentAsync(Attempt id, long attempts, CancellationToken cancellationToken)
        {
            long delivered = time.GetUtcNow().ToUnixTimeMilliseconds();
            await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
            await using DbTransaction tx = await db.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using DbCommand outcome = DatabaseCommands.Prepare(db, tx, provider, commands["outcome"], [2L, id.EventId, attempts]);
            if (await outcome.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                return false;
            }

            await using DbCommand accepted = DatabaseCommands.Prepare(db, tx, provider, commands["accepted"], [delivered, id.EventId]);
            if (await accepted.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) is not (0 or 1))
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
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
