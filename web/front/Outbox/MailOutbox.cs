namespace AgniWeb.Front;

internal enum MailState
{
    Uncertain,
    Limited,
    Sent,
    DefinitelyNotSent,
}

internal enum MailClaim { Unavailable, Limited, Claimed }

internal interface IMailStore<TId> where TId : notnull
{
    Task<MailClaim> TryClaimAsync(TId id, int attempt, CancellationToken cancellationToken);
    Task<bool> RecordAsync(TId id, int attempt, MailState result, CancellationToken cancellationToken);
}

internal interface IEncryptedMailDelivery<TId> where TId : notnull
{
    Task<MailState> SendAsync(TId id, CancellationToken cancellationToken);
}

internal sealed class MailOutbox<TId>(IMailStore<TId> store, IEncryptedMailDelivery<TId> delivery, int maximumAttempts)
    where TId : notnull
{
    public async Task<MailState?> TrySendAsync(TId id, int attempt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        cancellationToken.ThrowIfCancellationRequested();
        if (attempt < 1 || attempt > maximumAttempts)
        {
            return null;
        }

        MailClaim claim = await store.TryClaimAsync(id, attempt, cancellationToken).ConfigureAwait(false);
        if (claim != MailClaim.Claimed)
        {
            return claim == MailClaim.Limited ? MailState.Limited : null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        MailState result = await delivery.SendAsync(id, cancellationToken).ConfigureAwait(false);
        if (result is MailState.Sent or MailState.DefinitelyNotSent
            && await store.RecordAsync(id, attempt, result, cancellationToken).ConfigureAwait(false))
        {
            return result;
        }

        return MailState.Uncertain;
    }
}
