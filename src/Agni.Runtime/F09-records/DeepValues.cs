using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Agni.Runtime;

public static class DeepValues
{
    public const int StackBytes = 16 * 1024 * 1024;

    public const int MostHops = 16;

    [ThreadStatic]
    private static int t_hops;

    public static bool Enough() => RuntimeHelpers.TryEnsureSufficientExecutionStack();

    public static object? Continue(object work, object?[] arguments, SourceLocation location)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(arguments);
        var function = (Delegate)work;
        return Run(() => function.DynamicInvoke(arguments), location);
    }

    public static object? ContinueTyped<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] TDelegate>(
        TDelegate work, object?[] arguments, SourceLocation location) where TDelegate : Delegate =>
        Continue(work, arguments, location);

    public static T Run<T>(Func<T> work, SourceLocation? location)
    {
        ArgumentNullException.ThrowIfNull(work);
        int hops = t_hops + 1;
        if (hops > MostHops)
        {
            ProgramStop.Stop(StopKind.ValueTooDeep, location ?? new SourceLocation("an equality check", 0, 0), string.Empty);
        }

        T result = default!;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(
            () =>
            {
                t_hops = hops;
                try
                {
                    result = work();
                }
                catch (TargetInvocationException wrapped) when (wrapped.InnerException is { } inner)
                {
                    failure = ExceptionDispatchInfo.Capture(inner);
                }
                catch (Exception problem)
                {
                    failure = ExceptionDispatchInfo.Capture(problem);
                }
            },
            StackBytes)
        {
            IsBackground = true,
            Name = "Agni deep value",
        };
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result;
    }
}
