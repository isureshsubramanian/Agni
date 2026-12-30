using System.Collections.Frozen;
using System.Data;
using System.Data.Common;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal sealed partial class ProgramStore
{
    private readonly RowProvider provider;
    private readonly FrozenDictionary<string, string> commands;
    private readonly OpenDataConnectionAsync open;
    private readonly TimeProvider time;

    private ProgramStore(RowProvider provider, FrozenDictionary<string, string> commands,
        OpenDataConnectionAsync open, TimeProvider time)
    {
        this.provider = provider;
        this.commands = commands;
        this.open = open;
        this.time = time;
    }

    internal static ProgramStore? Open(RowProvider provider, IReadOnlyDictionary<string, string> reviewed,
        OpenDataConnectionAsync open, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(reviewed);
        var expected = ProposedCommands(provider);
        return reviewed.Count == expected.Count && reviewed.All(pair =>
            expected.TryGetValue(pair.Key, out string? statement) && statement == pair.Value)
            ? new(provider, expected, open, time) : null;
    }

    private DbCommand Prepare(DbConnection db, string name, params object[] values) =>
        DatabaseCommands.Prepare(db, null, provider, commands[name], values);

    internal async Task<string?> IssueAsync(ProgramRegistration proposal, HumanReview? review,
        CommandCatalog current, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ProgramPermissions grant = proposal.Permissions;
        if (current.Provider != provider || !grant.Matches(current) || review?.Matches(proposal.ReviewId, time.GetUtcNow()) != true)
        {
            return null;
        }

        string definition = grant.Definition();
        if (definition.Length > Frame.Most)
        {
            return null;
        }

        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = time.GetUtcNow();
        if (now >= grant.Expires || now < review.At)
        {
            return null;
        }

        await using DbCommand command = Prepare(db, "issue", proposal.KeyId, grant.Program.Value.ToString("N"),
            review.For, review.Reviewer, review.At.UtcTicks, now.UtcTicks, grant.Expires.UtcTicks, definition);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1 ? proposal.KeyId : null;
    }

    internal async Task<ProgramRegistration?> LoadAsync(ProgramIdentity program, string keyId, HumanReview? review,
        ApprovedActions approved, CommandCatalog current, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (current.Provider != provider || program.Value == Guid.Empty || !ProgramRegistration.ValidId(keyId) || review is null)
        {
            return null;
        }

        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbCommand command = Prepare(db, "load", keyId, program.Value.ToString("N"));
        await using DbDataReader row = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
        if (!await row.ReadAsync(cancellationToken).ConfigureAwait(false)
            || await ColumnReader.ReadTextAsync(row, 0, 108, 108, cancellationToken).ConfigureAwait(false) != review.For
            || await ColumnReader.ReadTextAsync(row, 1, 100, 100, cancellationToken).ConfigureAwait(false) != review.Reviewer
            || await row.GetFieldValueAsync<long>(2, cancellationToken).ConfigureAwait(false) != review.At.UtcTicks)
        {
            return null;
        }

        long issued = await row.GetFieldValueAsync<long>(3, cancellationToken).ConfigureAwait(false);
        long expires = await row.GetFieldValueAsync<long>(4, cancellationToken).ConfigureAwait(false);
        string definition = await ColumnReader.ReadTextAsync(row, 5, Frame.Most, Frame.Most, cancellationToken).ConfigureAwait(false);
        long now = time.GetUtcNow().UtcTicks;
        if (issued < review.At.UtcTicks || issued > now || expires <= now || expires > DateTimeOffset.MaxValue.UtcTicks
            || await row.ReadAsync(cancellationToken).ConfigureAwait(false)
            || ProgramPermissions.Restore(approved, current, program, definition, new(expires, TimeSpan.Zero)) is not { } permissions)
        {
            return null;
        }

        return ProgramRegistration.Restore(permissions, keyId, review, current, new(issued, TimeSpan.Zero));
    }

    internal async Task<bool> CancelAsync(ProgramIdentity program, string keyId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (program.Value == Guid.Empty || !ProgramRegistration.ValidId(keyId))
        {
            return false;
        }

        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        string owner = program.Value.ToString("N");
        await using DbCommand cancel = Prepare(db, "cancel", keyId, owner);
        int count = await cancel.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (count == 0)
        {
            await using DbCommand closed = Prepare(db, "closed", keyId, owner);
            if (await closed.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
            {
                return false;
            }
        }
        else if (count != 1)
        {
            return false;
        }

        End(program, keyId);
        return true;
    }

    internal async Task<int> PruneCancelledAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbCommand prune = Prepare(db, "prune", time.GetUtcNow().UtcTicks);
        int removed = await prune.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return removed is >= 0 and <= 32 ? removed : throw new InvalidDataException("Unexpected program cleanup result.");
    }
}
