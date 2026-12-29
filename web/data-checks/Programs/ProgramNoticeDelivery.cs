using System.Buffers;
using System.Data;
using System.Data.Common;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed class ProgramNoticeDelivery : IDisposable
{
    private readonly HttpClient client;
    private readonly Dispatcher dispatcher;
    private bool disposed;

    internal ProgramNoticeDelivery(RowProvider provider, OpenDataConnectionAsync open, IReadOnlyDictionary<string, string> commands,
        Uri endpoint, int maximumAttempts, int perMinute, X509Certificate2 clientCertificate, X509Certificate2 serviceCertificate,
        bool localhostTest = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumAttempts);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(perMinute);
        client = NoticeChannel.CreateClient(endpoint, null,
            NoticeChannel.OperatorOptions(endpoint, clientCertificate, serviceCertificate, localhostTest));
        dispatcher = new(provider, open, commands, maximumAttempts, perMinute, client);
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
        int maximumAttempts, int perMinute, HttpClient client)
        : NoticeDispatcher(provider, open, commands, maximumAttempts, perMinute, client, TimeProvider.System, 45)
    {
        protected override bool ValidId(string id) => ProgramRegistration.ValidId(id);

        protected override string Reference(string id) => id[ProgramRegistration.Prefix.Length..];

        public override Task<bool> RecordAsync(NoticeAttempt id, int attempt, MailState result, CancellationToken cancellationToken) =>
            ReviewedProgramNotices.RecordAsync(Provider, Open, Commands, id.StorageId, attempt, result switch
            {
                MailState.Sent => true,
                MailState.DefinitelyNotSent => false,
                _ => throw new InvalidOperationException("Unknown program notice state."),
            }, cancellationToken);

        protected override async Task<ReadOnlyMemory<byte>?> BodyAsync(NoticeAttempt id, CancellationToken cancellationToken)
        {
            await using DbConnection db = await Open(null, cancellationToken).ConfigureAwait(false);
            await using DbCommand command = Prepare(db, "recipient", id.StorageId, (long)id.Number);
            await using DbDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            string program = await ColumnReader.ReadTextAsync(reader, 0, 32, 32, cancellationToken).ConfigureAwait(false);
            long ticks = await reader.GetFieldValueAsync<long>(1, cancellationToken).ConfigureAwait(false);
            if (!ReviewedProgramNotices.ValidReference(program) || ticks <= 0 || ticks > DateTimeOffset.MaxValue.Ticks
                || await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidDataException("Invalid program notice details.");
            }

            ArrayBufferWriter<byte> buffer = new();
            using Utf8JsonWriter writer = new(buffer);
            writer.WriteStartObject();
            writer.WriteString("event_id", Reference(id.StorageId));
            writer.WriteString("event_kind", ReviewedProgramNotices.Kind);
            writer.WriteString("program_id", program);
            writer.WriteString("expires_utc", new DateTimeOffset(ticks, TimeSpan.Zero));
            writer.WriteEndObject();
            writer.Flush();
            return buffer.WrittenMemory;
        }
    }
}
