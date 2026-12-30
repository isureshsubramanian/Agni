using System.Data;
using System.Data.Common;
using AgniWatch;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed class UnfinishedFile
{
    internal UnfinishedFile(OperationStore source, IPrivateObjects storage, long owner, string id, int size, byte[] digest, long state)
    {
        Source = source;
        Storage = storage;
        Owner = owner;
        FileId = id;
        Bytes = size;
        Digest = digest;
        WaitingForRemoval = state == 2;
    }

    public long Owner { get; }
    public string FileId { get; }
    public int Bytes { get; }
    public bool WaitingForRemoval { get; }
    internal OperationStore Source { get; }
    internal IPrivateObjects Storage { get; }
    internal byte[] Digest { get; }
}

internal sealed partial class OperationStore
{
    internal async Task<IReadOnlyList<UnfinishedFile>> UnfinishedAsync(long owner, IPrivateObjects storage,
        string after, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using DbConnection db = await open(owner, cancellationToken).ConfigureAwait(false);
        await using DbCommand command = Command(db, null, "unfinished", [application.ToString("N"), owner, after]);
        await using DbDataReader rows = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
        List<UnfinishedFile> page = [];
        string previous = after;
        while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string id = await rows.GetFieldValueAsync<string>(0, cancellationToken).ConfigureAwait(false);
            long size = await rows.GetFieldValueAsync<long>(1, cancellationToken).ConfigureAwait(false);
            var digest = await rows.GetFieldValueAsync<byte[]>(2, cancellationToken).ConfigureAwait(false);
            long state = await rows.GetFieldValueAsync<long>(3, cancellationToken).ConfigureAwait(false);
            if (page.Count >= 32 || !StoredName.Valid(id) || string.CompareOrdinal(id, previous) <= 0
                || size is <= 0 or > int.MaxValue || state is not (0 or 2) || digest.Length != System.Security.Cryptography.SHA256.HashSizeInBytes)
            {
                throw new InvalidDataException();
            }

            page.Add(new(this, storage, owner, id, (int)size, digest, state));
            previous = id;
        }

        return page;
    }

    internal async Task<bool> ReconcileAsync(UnfinishedFile file, IEventLog history, CancellationToken cancellationToken)
    {
        Entry selected = new(file.Owner, file.FileId, file.Bytes, file.Digest, file.WaitingForRemoval ? 2 : 0);
        if (System.Transactions.Transaction.Current is not null || !ReferenceEquals(this, file.Source)
            || !selected.Matches(await FindAsync(file.Owner, file.Owner, file.FileId, cancellationToken).ConfigureAwait(false))
            || !history.CanWrite || selected.State == 0
                && !await ChangeFileAsync(file.Owner, selected, "withdraw", cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        if (!history.CanWrite || !await file.Storage.RemoveAsync(application, file.FileId, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        try
        {
            await using Stream? remaining = await file.Storage.OpenReadAsync(application, file.FileId, cancellationToken).ConfigureAwait(false);
            if (remaining is not null)
            {
                return false;
            }
        }
        catch (FileNotFoundException)
        {
        }

        return history.CanWrite && await ChangeFileAsync(file.Owner, selected with { State = 2 }, "forget", cancellationToken).ConfigureAwait(false);
    }
}
