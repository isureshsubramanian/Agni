using System.Collections.Frozen;
using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal sealed partial class OperationStore
{
    private readonly Guid application;
    private readonly RowProvider provider;
    internal RowProvider Provider => provider;
    private readonly OpenDataConnectionAsync open;
    private readonly FrozenDictionary<string, string> sql;
    private readonly TimeProvider clock;

    private OperationStore(Guid application, RowProvider provider, OpenDataConnectionAsync open,
        FrozenDictionary<string, string> sql, TimeProvider clock)
    {
        this.application = application;
        this.provider = provider;
        this.open = open;
        this.sql = sql;
        this.clock = clock;
    }

    internal static OperationStore? Open(Guid application, RowProvider provider, OpenDataConnectionAsync open,
        IReadOnlyDictionary<string, string> reviewed, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(reviewed);
        ArgumentNullException.ThrowIfNull(clock);
        var expected = OperationSql.Propose(provider);
        return application != Guid.Empty && expected.Count == reviewed.Count
            && reviewed.All(item => expected.TryGetValue(item.Key, out string? text) && text == item.Value)
            ? new(application, provider, open, expected, clock) : null;
    }

    private DbCommand Command(DbConnection db, DbTransaction? transaction, string name, object[] values) =>
        DatabaseCommands.Prepare(db, transaction, provider, sql[name], values);

    private async Task<int> WriteAsync(DbTransaction transaction, string name, object[] values,
        CancellationToken cancellationToken)
    {
        await using DbCommand command = Command(transaction.Connection ?? throw new InvalidOperationException(),
            transaction, name, values);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    internal sealed record Operation(Guid Id, TimeSpan Retention, int MostBytes);

    internal sealed record VerifiedRequest(long Person, Guid Number, DateTimeOffset Issued)
    {
        public override string ToString() => nameof(VerifiedRequest);
    }

    internal async Task<byte[]?> OnceAsync(Operation operation, VerifiedRequest request, ReadOnlyMemory<byte> content,
        Func<DbTransaction, CancellationToken, Task<bool>> authorized,
        Func<DbTransaction, CancellationToken, Task<byte[]?>> change, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (operation.Id == Guid.Empty || operation.MostBytes is < 0 or > Frame.Most || request.Person <= 0
            || request.Number == Guid.Empty || content.Length > Frame.Most || System.Transactions.Transaction.Current is not null
            || SavedLifetime.End(request.Issued, operation.Retention, clock.GetUtcNow()) is not long end)
        {
            return null;
        }

        object[] key = [application.ToString("N"), request.Person, operation.Id.ToString("N"), request.Number.ToString("N"),
            SHA256.HashData(content.Span), end];
        await using DbConnection db = await open(request.Person, cancellationToken).ConfigureAwait(false);
        await using DbTransaction tx = await db.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (!await authorized(tx, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        int claimed = await WriteAsync(tx, "claim", key, cancellationToken).ConfigureAwait(false);
        byte[]? response;
        if (claimed == 1)
        {
            byte[]? value = await change(tx, cancellationToken).ConfigureAwait(false);
            if (value is null || value.Length > operation.MostBytes)
            {
                return null;
            }

            response = value.AsSpan().ToArray();
            if (await WriteAsync(tx, "save", [.. key, response], cancellationToken).ConfigureAwait(false) != 1)
            {
                return null;
            }
        }
        else if (claimed == 0)
        {
            await using DbCommand read = Command(db, tx, "read", key);
            await using DbDataReader row = await read.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
            if (!await row.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            await using Stream stream = row.GetStream(0);
            response = await CompleteBody.ReadAsync(stream, null, operation.MostBytes, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return null;
        }

        if (response is null || !await authorized(tx, cancellationToken).ConfigureAwait(false)
            || SavedLifetime.End(request.Issued, operation.Retention, clock.GetUtcNow()) != end)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return response;
    }

    internal async Task<int> PruneAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbCommand command = Command(db, null, "prune", [application.ToString("N")]);
        int count = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return count is >= 0 and <= 32 ? count : throw new InvalidDataException();
    }
}
