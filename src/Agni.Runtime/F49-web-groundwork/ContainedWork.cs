using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class ContainedWork
{
    private static readonly AsyncLocal<Piece?> s_piece = new(static change => WorkSignal.Use(change.CurrentValue?.Scope.Signal));

    [ThreadStatic]
    private static Visit? t_visit;

    internal static Scope? Current => s_piece.Value?.Scope;

    public static CancellationToken Token => Current?.Token ?? CancellationToken.None;

    public static async Task<ContainedStop?> Run(Func<Task> work) =>
        (await Run(work, Timeout.InfiniteTimeSpan, CancellationToken.None).ConfigureAwait(false)).Stop;

    public static async Task<ContainedResult> Run(Func<Task> work, TimeSpan limit, CancellationToken visitorLeft)
    {
        using var timer = new CancellationTokenSource(limit);
        return await Run(work, timer.Token, visitorLeft).ConfigureAwait(false);
    }

    public static async Task<ContainedResult> Run(Func<Task> work, CancellationToken timeUp, CancellationToken visitorLeft)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (Current is not null)
        {
            throw new InvalidOperationException("Contained work cannot start inside other contained work.");
        }

        using var scope = new Scope();
        try
        {
            await using ConfiguredAsyncDisposable left = visitorLeft.UnsafeRegister(EndWith(ContainedEnding.VisitorLeft), scope).ConfigureAwait(false);
            await using ConfiguredAsyncDisposable timeOver = timeUp.UnsafeRegister(EndWith(ContainedEnding.TimeUp), scope).ConfigureAwait(false);
            try
            {
                await scope.Part(work).ConfigureAwait(false);
            }
            catch (Exception) when (scope.Ended)
            {
            }
            finally
            {
                await scope.AllParts().ConfigureAwait(false);
            }
        }
        finally
        {
            await scope.Close().ConfigureAwait(false);
        }

        return scope.Result;
    }

    public static Task Until(Task work)
    {
        ArgumentNullException.ThrowIfNull(work);
        Observe(work);
        return work.WaitAsync(Token);
    }

    public static Task<T> Until<T>(Task<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        Observe(work);
        return work.WaitAsync(Token);
    }

    public static void Continue()
    {
        if (Current is { Ended: true } scope)
        {
            scope.Leave();
        }
    }

    private static void Observe(Task work) =>
        _ = work.ContinueWith(static late => _ = late.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private static Action<object?> EndWith(ContainedEnding ending) =>
        scope => ((Scope)scope!).EndWork(new ContainedResult(ending, null));

    internal sealed class Scope : IDisposable
    {
        private readonly TaskCompletionSource _quiet = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _gate = new();
        private readonly List<Func<Task>> _waiting = [];
        private readonly List<Task> _endings = [];
        private readonly CancellationTokenSource _source = new();
        private Task _cancelling = Task.CompletedTask;
        private ContainedResult? _result;
        private int _running = 1;

        internal Scope() => Token = _source.Token;

        internal WorkSignal Signal { get; } = new();

        internal CancellationToken Token { get; }

        internal bool Ended => Volatile.Read(ref _result) is { Ending: not ContainedEnding.Finished };

        internal ContainedResult Result => Volatile.Read(ref _result) ?? throw new InvalidOperationException("The contained work is still running.");

        public void Dispose() => _source.Dispose();

        [System.Diagnostics.CodeAnalysis.DoesNotReturn]
        internal void StopHere(StopKind kind, string message)
        {
            EndWork(new ContainedResult(ContainedEnding.CheckFailed, new ContainedStop(kind, message)));
            Leave();
        }

        internal void EndWork(ContainedResult result)
        {
            if (Interlocked.CompareExchange(ref _result, result, null) is null)
            {
                Signal.TurnOn();
                Volatile.Write(ref _cancelling, _source.CancelAsync());
                StartEndings();
            }
        }

        [System.Diagnostics.CodeAnalysis.DoesNotReturn]
        internal void Leave()
        {
            while (t_visit is { } visit && ReferenceEquals(visit.Piece.Scope, this))
            {
                t_visit = visit.Outer;
                visit.PutBack();
                Interlocked.Decrement(ref visit.Piece.Visits);
            }

            throw new StopUnwinding();
        }

        internal static void Entered(AgniKeeper[] keepers)
        {
            Piece piece = s_piece.Value!;
            t_visit = new Visit(piece, keepers, [.. keepers.Select(static keeper => keeper.Values())], t_visit);
            Interlocked.Increment(ref piece.Visits);
        }

        internal void Left()
        {
            if (t_visit is { } visit && ReferenceEquals(visit.Piece.Scope, this))
            {
                t_visit = visit.Outer;
                Interlocked.Decrement(ref visit.Piece.Visits);
            }
        }

        internal async Task Part(Func<Task> work)
        {
            var piece = new Piece(this);
            s_piece.Value = piece;
            try
            {
                Continue();
                await work().ConfigureAwait(false);
            }
            finally
            {
                piece.CheckLeft();
            }
        }

        internal Task Start(Func<Task> work)
        {
            Interlocked.Increment(ref _running);
            Task part = Task.Run(async () =>
            {
                try
                {
                    await Part(work).ConfigureAwait(false);
                }
                finally
                {
                    OneDone();
                }
            });
            Observe(part);
            return part;
        }

        internal Task<T> Start<T>(Func<Task<T>> work)
        {
            Task<T> part = Answer();
            Observe(part);
            return part;

            async Task<T> Answer()
            {
                T answer = default!;
                await Start(async () => { answer = await work().ConfigureAwait(false); }).ConfigureAwait(false);
                return answer;
            }
        }

        internal void AtEnd(Func<Task> ending)
        {
            lock (_gate)
            {
                _waiting.Add(ending);
            }

            if (Ended)
            {
                StartEndings();
            }
        }

        private void StartEndings()
        {
            lock (_gate)
            {
                _endings.AddRange(_waiting.Select(static ending => Task.Run(ending)));
                _waiting.Clear();
            }
        }

        internal async Task AllParts()
        {
            OneDone();
            await _quiet.Task.ConfigureAwait(false);
            Interlocked.CompareExchange(ref _result, new ContainedResult(ContainedEnding.Finished, null), null);
        }

        internal async Task Close()
        {
            StartEndings();
            await Task.WhenAll(_endings).ConfigureAwait(false);
            await Volatile.Read(ref _cancelling).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (Result.Stop is { } stop && StopReport.Target() is not null)
            {
                await Task.Run(() => ProgramStop.Report(stop.Message)).ConfigureAwait(false);
            }
        }

        private void OneDone()
        {
            if (Interlocked.Decrement(ref _running) == 0)
            {
                _quiet.TrySetResult();
            }
        }
    }

    internal sealed class Piece(Scope scope)
    {
        internal int Visits;

        internal Scope Scope { get; } = scope;

        internal void CheckLeft()
        {
            if (Volatile.Read(ref Visits) != 0)
            {
                ProgramStop.StopProcess(ProgramStop.Format(StopKind.InvariantBroken, new SourceLocation("a contained request", 0, 0),
                    "an unexpected .NET error left a keeper half changed"));
            }
        }
    }

    private sealed record Visit(Piece Piece, AgniKeeper[] Keepers, object?[][] Before, Visit? Outer)
    {
        internal void PutBack()
        {
            for (int i = 0; i < Keepers.Length; i++)
            {
                Keepers[i].PutBack(Before[i]);
            }

            AgniKeeper.Unlock(Keepers);
        }
    }

    private sealed class StopUnwinding() : Exception("Agni is ending this request after a stop.");
}
