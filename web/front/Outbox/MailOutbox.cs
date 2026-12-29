namespace AgniWeb.Front;

internal enum MailState
{
    Uncertain,
    Saved,
    Sent,
    DefinitelyNotSent,
}

internal readonly record struct MailProgress(int Attempts, MailState State);

internal interface IMailStore<TId> where TId : notnull
{
    Task<bool> TryChangeAsync(TId id, MailProgress expected, MailProgress next, CancellationToken cancellationToken);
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

        MailProgress expected = new(attempt - 1, attempt == 1 ? MailState.Saved : MailState.DefinitelyNotSent);
        MailProgress claim = new(attempt, MailState.Uncertain);
        if (!await store.TryChangeAsync(id, expected, claim, cancellationToken))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        MailState result = await delivery.SendAsync(id, cancellationToken);
        if (result is MailState.Sent or MailState.DefinitelyNotSent
            && await store.TryChangeAsync(id, claim, new(attempt, result), cancellationToken))
        {
            return result;
        }

        return MailState.Uncertain;
    }
}
