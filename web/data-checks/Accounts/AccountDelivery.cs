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
    }

    public Task<DeliveryStatus> TrySendAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return dispatcher.TrySendAsync(cancellationToken);
    }

    public void Dispose()
    {
        disposed = true;
        client.Dispose();
    }

    private sealed class Dispatcher(RowProvider provider, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> commands,
        int maximumAttempts, int perMinute, HttpClient client, TimeProvider time)
        : NoticeDispatcher(provider, open, commands, maximumAttempts, perMinute, client, time, 32)
    {
        protected override bool ValidId(string id) => id.Length == 32 && Guid.TryParseExact(id, "N", out _);

        protected override string Reference(string id) => id;

        public override Task<bool> RecordAsync(NoticeAttempt id, int attempt, MailState result, CancellationToken cancellationToken)
        {
            long? acceptedAt = result switch
            {
                MailState.Sent => Clock.GetUtcNow().ToUnixTimeMilliseconds(),
                MailState.DefinitelyNotSent => null,
                _ => throw new InvalidOperationException("Unknown notice state."),
            };
            return ReviewedNoticeService.RecordAsync(Provider, Open, Commands, id.StorageId, attempt, acceptedAt, cancellationToken);
        }

        protected override async Task<ReadOnlyMemory<byte>?> BodyAsync(NoticeAttempt id, CancellationToken cancellationToken)
        {
            await using DbConnection db = await Open(null, cancellationToken).ConfigureAwait(false);
            await using DbCommand recipient = Prepare(db, "recipient", id.StorageId, (long)id.Number);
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
            writer.WriteString("event_id", id.StorageId);
            writer.WriteString("event_kind", kind);
            writer.WriteString("recipient", selected.Address);
            writer.WriteEndObject();
            writer.Flush();
            return buffer.WrittenCount <= 4096 ? buffer.WrittenMemory : null;
        }
    }
}
