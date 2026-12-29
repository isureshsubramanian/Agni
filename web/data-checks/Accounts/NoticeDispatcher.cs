using System.Data;
using System.Data.Common;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal readonly record struct NoticeAttempt(string StorageId, int Number);

internal abstract class NoticeDispatcher(RowProvider provider, OpenDataConnectionAsync open,
    IReadOnlyDictionary<string, string> commands, int maximumAttempts, int perMinute, HttpClient client, TimeProvider time,
    int idLength) : IMailStore<NoticeAttempt>, IEncryptedMailDelivery<NoticeAttempt>
{
    protected RowProvider Provider => provider;
    protected OpenDataConnectionAsync Open => open;
    protected IReadOnlyDictionary<string, string> Commands => commands;
    protected TimeProvider Clock { get; } = time;

    protected abstract bool ValidId(string id);
    protected abstract string Reference(string id);
    protected abstract Task<ReadOnlyMemory<byte>?> BodyAsync(NoticeAttempt id, CancellationToken cancellationToken);
    public abstract Task<bool> RecordAsync(NoticeAttempt id, int attempt, MailState result, CancellationToken cancellationToken);

    internal async Task<DeliveryStatus> TrySendAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (await PendingAsync(cancellationToken).ConfigureAwait(false) is not { } attempt)
            {
                return DeliveryStatus.Idle;
            }

            MailOutbox<NoticeAttempt> outbox = new(this, this, maximumAttempts);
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

    private readonly NoticeSweep sweep = new(time);

    protected DbCommand Prepare(DbConnection db, string name, params object[] values) =>
        DatabaseCommands.Prepare(db, null, provider, commands[name], values);

    private async Task<NoticeAttempt?> PendingAsync(CancellationToken cancellationToken)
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

        string id = await ColumnReader.ReadTextAsync(reader, 0, idLength, idLength, cancellationToken).ConfigureAwait(false);
        long attempts = await reader.GetFieldValueAsync<object>(1, cancellationToken).ConfigureAwait(false) switch
        {
            long count => count,
            int count => count,
            short count => count,
            _ => -1,
        };
        if (!ValidId(id) || attempts < 0 || attempts >= maximumAttempts
            || await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException("The pending notice is invalid.");
        }

        return new NoticeAttempt(id, (int)attempts + 1);
    }

    public Task<MailClaim> TryClaimAsync(NoticeAttempt id, int attempt, CancellationToken cancellationToken) =>
        NoticeChannel.ClaimAsync(provider, open, commands, [id.StorageId, attempt - 1L], perMinute, cancellationToken);

    public async Task<MailState> SendAsync(NoticeAttempt id, CancellationToken cancellationToken)
    {
        if (await BodyAsync(id, cancellationToken).ConfigureAwait(false) is not { } body)
        {
            return MailState.DefinitelyNotSent;
        }

        return await NoticeChannel.PostAsync(client, Reference(id.StorageId), body, cancellationToken).ConfigureAwait(false);
    }
}
