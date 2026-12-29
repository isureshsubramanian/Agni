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
    private readonly Dispatcher dispatcher;
    private readonly MailOutbox<Attempt> outbox;
    private bool disposed;

    internal AccountDelivery(RowProvider provider, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> commands,
        Uri endpoint, int maximumAttempts, int perMinute, TimeProvider time, X509Certificate2 clientCertificate,
        X509Certificate2 serviceCertificate, bool localhostTest = false)
        : this(provider, open, commands, endpoint, maximumAttempts, perMinute, time, null,
            NoticeChannel.OperatorOptions(endpoint, clientCertificate, serviceCertificate, localhostTest))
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
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(perMinute);
        client = NoticeChannel.CreateClient(endpoint, localhostCertificate, mutual);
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

        public Task<MailClaim> TryClaimAsync(Attempt id, int attempt, CancellationToken cancellationToken) =>
            NoticeChannel.ClaimAsync(provider, open, commands, [id.EventId, attempt - 1L], perMinute, cancellationToken);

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

            return await NoticeChannel.PostAsync(client, id.EventId, body, cancellationToken).ConfigureAwait(false);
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
