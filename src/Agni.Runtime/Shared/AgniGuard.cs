using System.Runtime.ExceptionServices;

namespace Agni.Runtime;

public sealed class AgniGuard
{
    private const int FirstSweep = 16;

    private AgniKeeper[]? _visited;
    private object?[][]? _before;
    private List<Task>? _started;
    private int _sweepAt = FirstSweep;
    private LibraryHandle? _transaction;
    private ExceptionDispatchInfo? _failure;

    public static void Enter(AgniKeeper[] keepers, AgniGuard guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        AgniKeeper.Lock(keepers);
        guard._visited = keepers;
        guard._before = ProgramStop.ClosesProgram ? null : AgniKeeper.Remember(keepers);
    }

    public static void Leave(AgniKeeper[] keepers, AgniGuard guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        guard._visited = null;
        guard._before = null;
        AgniKeeper.Unlock(keepers);
    }

    public static void Started(Task item, AgniGuard guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        if (ProgramStop.ClosesProgram)
        {
            return;
        }

        List<Task> started = guard._started ??= [];
        if (started.Count >= guard._sweepAt)
        {
            started.RemoveAll(static task => task.IsCompleted);
            guard._sweepAt = Math.Max(FirstSweep, started.Count * 2);
        }

        started.Add(item);
    }

    public static void Began(LibraryHandle transaction, AgniGuard guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        if (transaction is { InTransaction: true })
        {
            guard._transaction = transaction;
        }
    }

    public static void Failed(Exception error, AgniGuard guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        guard._failure = ExceptionDispatchInfo.Capture(error);
        if (guard._visited is not { } keepers)
        {
            return;
        }

        guard._visited = null;
        try
        {
            if (guard._before is { } before)
            {
                AgniKeeper.PutBack(keepers, before);
            }
        }
        finally
        {
            AgniKeeper.Unlock(keepers);
        }
    }

    public void PassOn() => _failure!.Throw();

    public async Task Settle()
    {
        if (_started is { } started)
        {
            await Task.WhenAll(started).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (_transaction is { } transaction)
        {
            await transaction.Undo().ConfigureAwait(false);
        }

        PassOn();
    }
}
