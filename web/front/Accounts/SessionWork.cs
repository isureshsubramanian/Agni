namespace AgniWeb.Front;

internal sealed class AccessEndedException : Exception;

internal sealed class SessionWork(TimeProvider time)
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);
    private readonly Lock gate = new();
    private readonly HashSet<Running> active = [];

    private sealed class Running(TestPerson person, byte[] fingerprint, CancellationTokenSource source)
    {
        internal TestPerson Person { get; } = person;
        internal byte[] Fingerprint { get; } = fingerprint;
        internal Task? Cancellation { get; private set; }
        internal void End() => Cancellation ??= source.CancelAsync();
    }

    internal void End(TestPerson person, byte[]? fingerprint)
    {
        lock (gate)
        {
            foreach (Running item in active)
            {
                if (ReferenceEquals(item.Person, person)
                    && (fingerprint is null || item.Fingerprint.AsSpan().SequenceEqual(fingerprint)))
                {
                    item.End();
                }
            }
        }
    }

    internal async Task<T> RunAsync<T>(TestPerson person, byte[] fingerprint, Func<CancellationToken, Task<bool>> permitted,
        Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using CancellationTokenSource monitor = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        Running running = new(person, fingerprint, stop);
        lock (gate)
        {
            active.Add(running);
        }

        Task watching = Task.CompletedTask;
        T answer;
        try
        {
            if (!await permitted(stop.Token).ConfigureAwait(false))
            {
                throw new AccessEndedException();
            }

            stop.Token.ThrowIfCancellationRequested();
            watching = WatchAsync(running, permitted, monitor.Token);
            answer = await work(stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            if (!await permitted(stop.Token).ConfigureAwait(false))
            {
                throw new AccessEndedException();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new AccessEndedException();
        }
        finally
        {
            await monitor.CancelAsync().ConfigureAwait(false);
            try
            {
                await watching.ConfigureAwait(false);
            }
            finally
            {
                lock (gate)
                {
                    active.Remove(running);
                }

                if (running.Cancellation is { } ending)
                {
                    await ending.ConfigureAwait(false);
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return stop.IsCancellationRequested ? throw new AccessEndedException() : answer;
    }

    private async Task WatchAsync(Running running, Func<CancellationToken, Task<bool>> permitted, CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(Interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await permitted(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or System.Text.Json.JsonException or ObjectDisposedException)
        {
        }

        lock (gate)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                running.End();
            }
        }
    }
}
