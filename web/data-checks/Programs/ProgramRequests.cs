using System.Data.Common;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal sealed partial class ProgramStore
{
    internal async Task<bool> ClaimAsync(ProgramRegistration registration, ProgramSignature signature,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (System.Transactions.Transaction.Current is not null || signature.KeyId != registration.KeyId || registration.Issued is null
            || !signature.Current(time.GetUtcNow().ToUnixTimeSeconds()))
        {
            return false;
        }

        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbCommand command = Prepare(db, "claim", signature.KeyId, registration.Permissions.Program.Value.ToString("N"),
            registration.ReviewId, signature.Number, signature.End * 1000, signature.Created * 1000);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1
            && signature.Current(time.GetUtcNow().ToUnixTimeSeconds());
    }

    internal async Task<bool> ConfirmAsync(DbConnection db, DbTransaction transaction, ProgramRegistration item,
        CancellationToken cancellationToken)
    {
        if (item.Issued is not { } issued || time.GetUtcNow() >= item.Permissions.Expires)
        {
            return false;
        }

        await using DbCommand check = DatabaseCommands.Prepare(db, transaction, provider, commands["active"],
            [item.KeyId, item.Permissions.Program.Value.ToString("N"), item.ReviewId, issued.UtcTicks, item.Permissions.Expires.UtcTicks]);
        return await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null
            && item.Issued.HasValue && time.GetUtcNow() < item.Permissions.Expires;
    }

    internal async Task<int> PruneRequestsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbCommand command = Prepare(db, "prune-requests");
        int count = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return count is >= 0 and <= 32 ? count : throw new InvalidDataException("Unexpected request cleanup result.");
    }
}
