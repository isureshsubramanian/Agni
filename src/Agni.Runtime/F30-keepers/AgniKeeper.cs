using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Agni.Runtime;

[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields)]
public abstract class AgniKeeper
{
    private static long s_nextCreationNumber;
    private static readonly ConcurrentDictionary<Type, FieldInfo[]> s_fields = new();

    private readonly long _creationNumber = Interlocked.Increment(ref s_nextCreationNumber);
    private readonly Lock _gate = new();

    protected AgniKeeper()
    {
    }

    [ThreadStatic]
    private static int t_unguarded;

    internal static bool VisitsUnguarded => t_unguarded > 0;

    public static void Enter(AgniKeeper[] keepers)
    {
        Lock(keepers);
        t_unguarded++;
    }

    public static void Leave(AgniKeeper[] keepers)
    {
        t_unguarded--;
        Unlock(keepers);
    }

    internal static object?[][] Remember(AgniKeeper[] keepers)
    {
        var before = new object?[keepers.Length][];
        for (int i = 0; i < keepers.Length; i++)
        {
            FieldInfo[] fields = FieldsOf(keepers[i]);
            var values = new object?[fields.Length];
            for (int j = 0; j < fields.Length; j++)
            {
                values[j] = CollectionSharing.Share(fields[j].GetValue(keepers[i]));
            }

            before[i] = values;
        }

        return before;
    }

    internal static void PutBack(AgniKeeper[] keepers, object?[][] before)
    {
        for (int i = 0; i < keepers.Length; i++)
        {
            FieldInfo[] fields = FieldsOf(keepers[i]);
            for (int j = 0; j < fields.Length; j++)
            {
                fields[j].SetValue(keepers[i], before[i][j]);
            }
        }
    }

    private static FieldInfo[] FieldsOf(AgniKeeper keeper)
    {
        Type type = keeper.GetType();
        return s_fields.TryGetValue(type, out FieldInfo[]? fields)
            ? fields
            : s_fields.GetOrAdd(type, type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
    }

    internal static void Lock(AgniKeeper[] keepers)
    {
        ArgumentNullException.ThrowIfNull(keepers);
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
        ArgumentNullException.ThrowIfNull(keepers);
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
