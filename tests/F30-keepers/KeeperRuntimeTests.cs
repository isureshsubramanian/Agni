using System.Diagnostics;
using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Tests.Keepers;

internal static class KeeperRuntimeTests
{
    [Test(Smoke = true)]
    private static Task Keeper_locks_take_turns_in_creation_order(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("single keeper excludes concurrent visitors", Single_keeper_excludes_concurrent_visitors),
                ("duplicate keepers in one visit are entered and left once", Duplicate_keepers_in_one_visit_are_entered_and_left_once),
                ("locks are taken in creation order regardless of argument order", Locks_are_taken_in_creation_order_regardless_of_argument_order),
                ("two threads times ten thousand opposite-order visits finish within thirty seconds", Two_threads_times_ten_thousand_opposite_order_visits_finish_within_thirty_seconds),
            ],
            cancellationToken);

    private static async Task Single_keeper_excludes_concurrent_visitors(CancellationToken cancellationToken)
    {
        AgniKeeper.Enter([]);
        AgniKeeper.Leave([]);

        ExpectThrows<ArgumentNullException>(static () => AgniKeeper.Enter(null!));
        ExpectThrows<ArgumentNullException>(static () => AgniKeeper.Leave(null!));

        var guarded = new AccountKeeper(10);
        ExpectThrows<ArgumentException>(() => AgniKeeper.Enter([guarded, null!]));
        await ProbeUnlockedAsync([guarded], cancellationToken).ConfigureAwait(false);

        using var secondTrying = new ManualResetEventSlim(false);
        int secondEntered = 0;

        AgniKeeper.Enter([guarded]);
        Task secondVisitor;
        bool heldByCaller = true;
        try
        {
            secondVisitor = Task.Run(
                () =>
                {
                    secondTrying.Set();
                    AgniKeeper.Enter([guarded]);
                    try
                    {
                        Interlocked.Exchange(ref secondEntered, 1);
                        guarded.Balance += 5;
                    }
                    finally
                    {
                        AgniKeeper.Leave([guarded]);
                    }
                },
                CancellationToken.None);

            secondTrying.Wait(cancellationToken);
            _ = cancellationToken.WaitHandle.WaitOne(25);
            Check.Equal(0, Volatile.Read(ref secondEntered), "second visitor waits while first holds the keeper");
            guarded.Balance = 20;
            AgniKeeper.Leave([guarded]);
            heldByCaller = false;
        }
        finally
        {
            if (heldByCaller)
            {
                AgniKeeper.Leave([guarded]);
            }
        }

        await secondVisitor.WaitAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal(1, Volatile.Read(ref secondEntered), "second visitor entered after release");
        Check.Equal(25L, guarded.Balance, "updates ran in turn");
    }

    private static async Task Duplicate_keepers_in_one_visit_are_entered_and_left_once(CancellationToken cancellationToken)
    {
        var first = new AccountKeeper(1);
        var second = new AccountKeeper(2);
        var third = new AccountKeeper(3);

        AgniKeeper[] pairDuplicate = [first, first];
        AgniKeeper.Enter(pairDuplicate);
        first.Balance += 10;
        AgniKeeper.Leave(pairDuplicate);
        await ProbeUnlockedAsync([first], cancellationToken).ConfigureAwait(false);

        AgniKeeper[] tripleDuplicate = [second, first, second];
        AgniKeeper.Enter(tripleDuplicate);
        Check.True(ReferenceEquals(second, tripleDuplicate[0]), "caller array order stays intact");
        Check.True(ReferenceEquals(first, tripleDuplicate[1]), "caller array order stays intact");
        AgniKeeper.Leave(tripleDuplicate);
        await ProbeUnlockedAsync([first, second], cancellationToken).ConfigureAwait(false);

        AgniKeeper[] manyDuplicates = [third, first, third, second, first];
        AgniKeeper.Enter(manyDuplicates);
        first.Balance += 1;
        second.Balance += 1;
        third.Balance += 1;
        AgniKeeper.Leave(manyDuplicates);
        await ProbeUnlockedAsync([first, second, third], cancellationToken).ConfigureAwait(false);
    }

    private static async Task Locks_are_taken_in_creation_order_regardless_of_argument_order(CancellationToken cancellationToken)
    {
        var first = new AccountKeeper(0);
        var second = new AccountKeeper(0);
        var third = new AccountKeeper(0);

        using var visitorStarting = new ManualResetEventSlim(false);
        using var visitorEnteredAll = new ManualResetEventSlim(false);

        AgniKeeper.Enter([second]);
        bool holdingSecond = true;
        Task? visitor = null;
        Task? blockedOnFirst = null;
        try
        {
            visitor = Task.Run(
                () =>
                {
                    visitorStarting.Set();
                    AgniKeeper.Enter([third, second, first]);
                    try
                    {
                        visitorEnteredAll.Set();
                    }
                    finally
                    {
                        AgniKeeper.Leave([third, second, first]);
                    }
                },
                CancellationToken.None);

            visitorStarting.Wait(cancellationToken);

            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(5))
            {
                Task probeFirst = Task.Run(
                    () =>
                    {
                        AgniKeeper.Enter([first]);
                        AgniKeeper.Leave([first]);
                    },
                    CancellationToken.None);

                Task finished = Task.WhenAny(probeFirst, Task.Delay(30, cancellationToken)).GetAwaiter().GetResult();
                if (!ReferenceEquals(finished, probeFirst))
                {
                    blockedOnFirst = probeFirst;
                    break;
                }

                probeFirst.Wait(cancellationToken);
            }

            Check.True(blockedOnFirst is not null, "visitor acquired the earlier keeper 'first' before blocking on 'second'");
            Check.True(!visitorEnteredAll.IsSet, "visitor is still waiting on 'second'");

            ProbeUnlockedAsync([third], cancellationToken).GetAwaiter().GetResult();

            AgniKeeper.Leave([second]);
            holdingSecond = false;
        }
        finally
        {
            if (holdingSecond)
            {
                AgniKeeper.Leave([second]);
            }
        }

        await Task.WhenAll(visitor!, blockedOnFirst!).WaitAsync(cancellationToken).ConfigureAwait(false);
        Check.True(visitorEnteredAll.IsSet, "visitor completed its visit once 'second' was released");
    }

    private static async Task Two_threads_times_ten_thousand_opposite_order_visits_finish_within_thirty_seconds(CancellationToken cancellationToken)
    {
        const int Rounds = 10_000;
        TimeSpan limit = TimeSpan.FromSeconds(30);

        var first = new AccountKeeper(Rounds);
        var second = new AccountKeeper(Rounds);
        AgniKeeper[] forward = [first, second];
        AgniKeeper[] backward = [second, first];

        using var startTogether = new Barrier(2);
        int overlapDetected = 0;
        var firstFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var watch = Stopwatch.StartNew();

        var threadOne = new Thread(() => RunRounds(forward, first, second, Rounds, startTogether, ref overlapDetected, firstFinished))
        {
            IsBackground = true,
            Name = "keeper-forward",
        };
        var threadTwo = new Thread(() => RunRounds(backward, second, first, Rounds, startTogether, ref overlapDetected, secondFinished))
        {
            IsBackground = true,
            Name = "keeper-backward",
        };

        threadOne.Start();
        threadTwo.Start();

        await Task.WhenAll(firstFinished.Task, secondFinished.Task).WaitAsync(limit, cancellationToken).ConfigureAwait(false);
        watch.Stop();

        Check.True(watch.Elapsed < limit, "finished within 30 seconds");
        Check.Equal(0, Volatile.Read(ref overlapDetected), "no concurrent overlap inside keeper visits");
        Check.Equal((long)Rounds, first.Balance, "first keeper final balance");
        Check.Equal((long)Rounds, second.Balance, "second keeper final balance");
        Check.Equal(Rounds * 2L, first.Visits, "first keeper total visits");
        Check.Equal(Rounds * 2L, second.Visits, "second keeper total visits");
        Check.True(ReferenceEquals(second, backward[0]) && ReferenceEquals(first, backward[1]), "backward array order preserved");
    }

    private static void RunRounds(
        AgniKeeper[] visitOrder,
        AccountKeeper source,
        AccountKeeper destination,
        int rounds,
        Barrier startTogether,
        ref int overlapDetected,
        TaskCompletionSource finished)
    {
        try
        {
            startTogether.SignalAndWait();
            for (int i = 0; i < rounds; i++)
            {
                AgniKeeper.Enter(visitOrder);
                try
                {
                    if (source.ActiveVisitors != 0 || destination.ActiveVisitors != 0)
                    {
                        Interlocked.Increment(ref overlapDetected);
                    }

                    source.ActiveVisitors++;
                    destination.ActiveVisitors++;
                    source.Balance--;
                    destination.Balance++;
                    source.Visits++;
                    destination.Visits++;
                    destination.ActiveVisitors--;
                    source.ActiveVisitors--;
                }
                finally
                {
                    AgniKeeper.Leave(visitOrder);
                }
            }

            finished.SetResult();
        }
        catch (Exception failure)
        {
            finished.SetException(failure);
        }
    }

    private static Task ProbeUnlockedAsync(AgniKeeper[] keepers, CancellationToken cancellationToken) =>
        Task.Run(
            () =>
            {
                AgniKeeper.Enter(keepers);
                AgniKeeper.Leave(keepers);
            },
            cancellationToken).WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

    private static void ExpectThrows<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        Check.Fail($"expected {typeof(TException).Name} to be thrown");
    }

    private sealed class AccountKeeper(long initialBalance) : AgniKeeper
    {
        public long Balance { get; set; } = initialBalance;

        public long Visits { get; set; }

        public int ActiveVisitors { get; set; }
    }
}
