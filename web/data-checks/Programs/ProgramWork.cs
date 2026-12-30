using System.Data.Common;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal sealed partial class ProgramStore
{
    private readonly Lock gate = new();
    private readonly Dictionary<ProgramRegistration, int> running = [];

    private void End(ProgramIdentity program, string keyId)
    {
        lock (gate)
        {
            foreach (var item in running.Keys)
            {
                if (item.Permissions.Program == program && item.KeyId == keyId)
                {
                    item.Stop();
                }
            }
        }
    }

    private async Task<bool> ActiveAsync(ProgramRegistration item, CancellationToken cancellationToken)
    {
        if (item.Issued is not { } issued || time.GetUtcNow() >= item.Permissions.Expires)
        {
            return false;
        }

        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbCommand query = Prepare(db, "active", item.KeyId, item.Permissions.Program.Value.ToString("N"),
            item.ReviewId, issued.UtcTicks, item.Permissions.Expires.UtcTicks);
        bool found = await query.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
        DateTimeOffset now = time.GetUtcNow();
        return found && issued <= now && now < item.Permissions.Expires && item.Issued.HasValue;
    }

    internal async Task<T> WhileCurrentAsync<T>(ProgramRegistration registration, ProgramIdentity caller,
        string keyId, string verifiedPublicKeyId, ProgramAction action, CommandCatalog current,
        Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (current.Provider != provider)
        {
            throw new AccessEndedException();
        }

        using var work = registration.LinkWork(caller, keyId, verifiedPublicKeyId, action, current,
            time.GetUtcNow(), cancellationToken) ?? throw new AccessEndedException();
        using var monitor = CancellationTokenSource.CreateLinkedTokenSource(work.Token);
        lock (gate)
        {
            running[registration] = running.GetValueOrDefault(registration) + 1;
        }

        T answer;
        Task watching = Task.CompletedTask;
        try
        {
            if (!await ActiveAsync(registration, work.Token).ConfigureAwait(false))
            {
                throw new AccessEndedException();
            }

            watching = WatchAsync(registration, monitor.Token);
            work.Token.ThrowIfCancellationRequested();
            answer = await read(work.Token).ConfigureAwait(false);
            work.Token.ThrowIfCancellationRequested();
            if (!await ActiveAsync(registration, work.Token).ConfigureAwait(false))
            {
                throw new AccessEndedException();
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new AccessEndedException();
        }
        finally
        {
            lock (gate)
            {
                if (--running[registration] == 0)
                {
                    running.Remove(registration);
                }
            }

            await monitor.CancelAsync().ConfigureAwait(false);
            await watching.ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return work.IsCancellationRequested || registration.Issued is null || time.GetUtcNow() >= registration.Permissions.Expires
            ? throw new AccessEndedException() : answer;
    }

    private async Task WatchAsync(ProgramRegistration registration, CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(500), time);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await ActiveAsync(registration, cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
        }

        registration.Stop();
    }
}
