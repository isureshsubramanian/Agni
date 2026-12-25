namespace Agni.Runtime;

public abstract partial class AgniKeeper
{
    private static long s_nextCreationNumber;

    private readonly long _creationNumber = Interlocked.Increment(ref s_nextCreationNumber);
    private readonly Lock _gate = new();

    protected AgniKeeper()
    {
    }

    public static void Enter(AgniKeeper[] keepers)
    {
        ArgumentNullException.ThrowIfNull(keepers);
        if (ContainedWork.Current is null)
        {
            Acquire(keepers);
            return;
        }

        ContainedWork.Continue();
        Acquire(keepers);
        bool entered = false;
        try
        {
            ContainedWork.Scope.Entered(keepers);
            entered = true;
        }
        finally
        {
            if (!entered)
            {
                Unlock(keepers);
            }
        }
    }

    public static void Leave(AgniKeeper[] keepers)
    {
        ArgumentNullException.ThrowIfNull(keepers);
        if (ContainedWork.Current is { } scope)
        {
            ContainedWork.Continue();
            scope.Left();
        }

        Unlock(keepers);
    }

    private static void Acquire(AgniKeeper[] keepers)
    {
        switch (keepers.Length)
        {
            case 0:
                return;
            case 1:
            {
                AgniKeeper only = RequireKeeper(keepers[0], nameof(keepers));
                only._gate.Enter();
                return;
            }

            case 2:
            {
                AgniKeeper first = RequireKeeper(keepers[0], nameof(keepers));
                AgniKeeper second = RequireKeeper(keepers[1], nameof(keepers));
                if (ReferenceEquals(first, second))
                {
                    first._gate.Enter();
                }
                else if (first._creationNumber < second._creationNumber)
                {
                    EnterPair(first, second);
                }
                else
                {
                    EnterPair(second, first);
                }

                return;
            }

            default:
            {
                AgniKeeper[] ordered = OrderedCopy(keepers, nameof(keepers));
                int enteredUntil = -1;
                try
                {
                    for (int i = 0; i < ordered.Length; i++)
                    {
                        if (i == 0 || !ReferenceEquals(ordered[i], ordered[i - 1]))
                        {
                            ordered[i]._gate.Enter();
                            enteredUntil = i;
                        }
                    }
                }
                catch
                {
                    for (int i = enteredUntil; i >= 0; i--)
                    {
                        if (i == enteredUntil || !ReferenceEquals(ordered[i], ordered[i + 1]))
                        {
                            ordered[i]._gate.Exit();
                        }
                    }

                    throw;
                }

                return;
            }
        }
    }

    internal static void Unlock(AgniKeeper[] keepers)
    {
        switch (keepers.Length)
        {
            case 0:
                return;
            case 1:
            {
                AgniKeeper only = RequireKeeper(keepers[0], nameof(keepers));
                only._gate.Exit();
                return;
            }

            case 2:
            {
                AgniKeeper first = RequireKeeper(keepers[0], nameof(keepers));
                AgniKeeper second = RequireKeeper(keepers[1], nameof(keepers));
                if (ReferenceEquals(first, second))
                {
                    first._gate.Exit();
                }
                else if (first._creationNumber < second._creationNumber)
                {
                    second._gate.Exit();
                    first._gate.Exit();
                }
                else
                {
                    first._gate.Exit();
                    second._gate.Exit();
                }

                return;
            }

            default:
            {
                AgniKeeper[] ordered = OrderedCopy(keepers, nameof(keepers));
                for (int i = ordered.Length - 1; i >= 0; i--)
                {
                    if (i == ordered.Length - 1 || !ReferenceEquals(ordered[i], ordered[i + 1]))
                    {
                        ordered[i]._gate.Exit();
                    }
                }

                return;
            }
        }
    }

    private static void EnterPair(AgniKeeper earlier, AgniKeeper later)
    {
        earlier._gate.Enter();
        try
        {
            later._gate.Enter();
        }
        catch
        {
            earlier._gate.Exit();
            throw;
        }
    }

    private static AgniKeeper[] OrderedCopy(AgniKeeper[] keepers, string parameterName)
    {
        var copy = new AgniKeeper[keepers.Length];
        for (int i = 0; i < keepers.Length; i++)
        {
            copy[i] = RequireKeeper(keepers[i], parameterName);
        }

        Array.Sort(copy, static (left, right) => left._creationNumber.CompareTo(right._creationNumber));
        return copy;
    }

    private static AgniKeeper RequireKeeper(AgniKeeper? keeper, string parameterName) =>
        keeper ?? throw new ArgumentException("A keeper in the visit list is null.", parameterName);
}
