using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal sealed partial class OperationStore
{
    private sealed record Entry(long Person, string Name, int Size, byte[] Digest, long State)
    {
        internal object[] Values(Guid app) => [app.ToString("N"), Person, Name, (long)Size, Digest];

        internal bool Matches(Entry? other) => other is not null && Person == other.Person && Name == other.Name
            && State == other.State && Size == other.Size && Digest.AsSpan().SequenceEqual(other.Digest);

        public override string ToString() => nameof(Entry);
    }

    internal async Task<bool> StoreAsync(long person, StagedUpload upload, IPrivateObjects objects,
        Func<CancellationToken, Task<bool>> authorized, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (person <= 0 || System.Transactions.Transaction.Current is not null
            || !await authorized(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        var bytes = await upload.DownloadAsync(new(upload.Name, FileDownloadDecision.Allowed), cancellationToken).ConfigureAwait(false);
        if (bytes is null)
        {
            return false;
        }

        Entry entry = new(person, upload.Name, bytes.Content.Length, SHA256.HashData(bytes.Content), 0);
        if (!await ChangeFileAsync(person, entry, "stage", cancellationToken).ConfigureAwait(false)
            || !await objects.CreateAsync(application, entry.Name, bytes.Content, cancellationToken).ConfigureAwait(false)
            || await ReadStoredAsync(entry, entry.Size, objects, cancellationToken).ConfigureAwait(false) is null
            || !await authorized(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        return await ChangeFileAsync(person, entry, "publish", cancellationToken).ConfigureAwait(false);
    }

    internal async Task<StagedUpload.Attachment?> FetchAsync(long actor, long owner, string name, int maximum, IPrivateObjects objects,
        Func<CancellationToken, Task<FileDownloadAuthorization>> authorize, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (System.Transactions.Transaction.Current is not null || actor <= 0 || owner <= 0 || !StoredName.Valid(name)
            || FileDownload.GetHeaders(name, await authorize(cancellationToken).ConfigureAwait(false)) is not { } headers
            || await FindAsync(actor, owner, name, cancellationToken).ConfigureAwait(false) is not { State: 1 } entry
            || entry.Size > maximum)
        {
            return null;
        }

        byte[]? bytes = await ReadStoredAsync(entry, maximum, objects, cancellationToken).ConfigureAwait(false);
        return bytes is not null && entry.Matches(await FindAsync(actor, owner, name, cancellationToken).ConfigureAwait(false))
            && FileDownload.GetHeaders(name, await authorize(cancellationToken).ConfigureAwait(false)) is not null
            ? new(headers, bytes) : null;
    }

    private async Task<byte[]?> ReadStoredAsync(Entry entry, int maximum, IPrivateObjects objects, CancellationToken cancellationToken)
    {
        await using Stream? source = await objects.OpenReadAsync(application, entry.Name, cancellationToken).ConfigureAwait(false);
        return source is { CanRead: true }
            ? await StoredContent.ReadAsync(source, entry.Size, maximum, entry.Digest, cancellationToken).ConfigureAwait(false)
            : null;
    }

    internal async Task<bool> RemoveAsync(long actor, long owner, string name, IPrivateObjects objects,
        Func<CancellationToken, Task<bool>> authorized, bool abandoned, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (System.Transactions.Transaction.Current is not null || actor <= 0 || owner <= 0 || !StoredName.Valid(name)
            || !await authorized(cancellationToken).ConfigureAwait(false)
            || await FindAsync(actor, owner, name, cancellationToken).ConfigureAwait(false) is not { } entry
            || !await authorized(cancellationToken).ConfigureAwait(false)
            || entry.State != 2 && (entry.State != (abandoned ? 0 : 1)
                || !await ChangeFileAsync(actor, entry, "withdraw", cancellationToken).ConfigureAwait(false)))
        {
            return false;
        }

        return await objects.RemoveAsync(application, name, cancellationToken).ConfigureAwait(false)
            && await ChangeFileAsync(actor, entry with { State = 2 }, "forget", cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> ChangeFileAsync(long actor, Entry entry, string action, CancellationToken cancellationToken)
    {
        await using DbConnection db = await open(actor, cancellationToken).ConfigureAwait(false);
        await using DbTransaction tx = await db.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        object[] key = entry.Values(application);
        object[] quota = [key[0], entry.Person, (long)entry.Size];
        if (action == "stage" && await WriteAsync(tx, "reserve", quota, cancellationToken).ConfigureAwait(false) != 1
            || await WriteAsync(tx, action, action is "withdraw" or "forget" ? [.. key, entry.State] : key, cancellationToken).ConfigureAwait(false) != 1
            || action == "forget" && await WriteAsync(tx, "release", quota, cancellationToken).ConfigureAwait(false) != 1)
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<Entry?> FindAsync(long actor, long owner, string name, CancellationToken cancellationToken)
    {
        await using DbConnection db = await open(actor, cancellationToken).ConfigureAwait(false);
        await using DbCommand read = Command(db, null, "entry", [application.ToString("N"), owner, name]);
        await using DbDataReader row = await read.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
        if (!await row.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        long length = await row.GetFieldValueAsync<long>(0, cancellationToken).ConfigureAwait(false);
        byte[] digest = await row.GetFieldValueAsync<byte[]>(1, cancellationToken).ConfigureAwait(false);
        long state = await row.GetFieldValueAsync<long>(2, cancellationToken).ConfigureAwait(false);
        return length is > 0 and <= int.MaxValue && digest.Length == SHA256.HashSizeInBytes && state is >= 0 and <= 2
            ? new(owner, name, (int)length, digest, state) : null;
    }
}
