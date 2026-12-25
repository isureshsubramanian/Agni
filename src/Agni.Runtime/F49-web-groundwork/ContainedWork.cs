namespace Agni.Runtime;

public sealed record ContainedStop(StopKind Kind, string Message);

public static class ContainedWork
{
    private static readonly AsyncLocal<Piece?> s_piece = new();

    [ThreadStatic]
    private static Visit? t_visit;

    internal static Scope? Current => s_piece.Value?.Scope;

    public static async Task<ContainedStop?> Run(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (Current is not null)
        {
            throw new InvalidOperationException("Contained work cannot start inside other contained work.");
        }

        var scope = new Scope();
        try
        {
            await scope.Part(work).ConfigureAwait(false);
        }
        catch (Exception) when (scope.Stop is not null)
        {
        }
        finally
        {
            await scope.End().ConfigureAwait(false);
        }

        return scope.Stop;
    }

    public static void Continue()
    {
        if (Current is { Stop: not null } scope)
        {
            scope.Leave();
        }
    }

    internal sealed class Scope
    {
        private readonly TaskCompletionSource _quiet = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _gate = new();
        private readonly List<Func<Task>> _waiting = [];
        private readonly List<Task> _endings = [];
        private ContainedStop? _stop;
        private int _running = 1;

        internal ContainedStop? Stop => Volatile.Read(ref _stop);

        [System.Diagnostics.CodeAnalysis.DoesNotReturn]
        internal void StopHere(StopKind kind, string message)
        {
            if (Interlocked.CompareExchange(ref _stop, new ContainedStop(kind, message), null) is null)
            {
                StartEndings();
            }

            Leave();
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
            return Task.Run(async () =>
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
        }

        internal async Task<T> Start<T>(Func<Task<T>> work)
        {
            T answer = default!;
            await Start(async () => { answer = await work().ConfigureAwait(false); }).ConfigureAwait(false);
            return answer;
        }

        internal void AtEnd(Func<Task> ending)
        {
            lock (_gate)
            {
                _waiting.Add(ending);
            }

            if (Stop is not null)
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

        internal async Task End()
        {
            OneDone();
            await _quiet.Task.ConfigureAwait(false);
            StartEndings();
            await Task.WhenAll(_endings).ConfigureAwait(false);
            if (Stop is { } stop && StopReport.Target() is not null)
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
