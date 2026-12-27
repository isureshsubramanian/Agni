using System.Reflection;
using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public interface IAgniRangeBoundary
{
    void ValidateRanges();
}

public static class InterfaceBoundary
{
    private static readonly MethodInfo Clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

    public static object? CopyReceiver(object? receiver) => receiver is IAgniData ? Clone.Invoke(receiver, null) : receiver;

    [ThreadStatic]
    private static object? t_agniReceiver;

    [ThreadStatic]
    private static Assembly? t_agniCaller;

    public static string DotNetImplementationDetails(object? receiver, string iface) =>
        "a .NET class " + (receiver?.GetType().FullName ?? "(null)") + " was given as " + iface
        + "; in Agni 1.0 only Agni records can implement an Agni interface";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void AgniCallsNext(object? receiver, string iface, SourceLocation location)
    {
        CheckCall(receiver, iface, location);
        t_agniReceiver = receiver;
        t_agniCaller = RuntimeFeature.IsDynamicCodeSupported ? Assembly.GetCallingAssembly() : null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void AgniCallsNextFrom(object? receiver, string iface, SourceLocation location, RuntimeTypeHandle caller)
    {
        CheckCall(receiver, iface, location);
        t_agniReceiver = receiver;
        t_agniCaller = RuntimeFeature.IsDynamicCodeSupported ? Assembly.GetCallingAssembly() : Type.GetTypeFromHandle(caller)?.Assembly;
    }

    private static void CheckCall(object? receiver, string iface, SourceLocation location)
    {
        if (receiver is not IAgniData)
        {
            ProgramStop.Stop(StopKind.RequiresBroken, location, DotNetImplementationDetails(receiver, iface));
        }

        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            ProgramStop.Stop(StopKind.CallsTooDeep, location, "a call through " + iface);
        }
    }

    public static void AgniCallDone()
    {
        t_agniReceiver = null;
        t_agniCaller = null;
    }

    public static bool BridgeTrusted(object? self)
    {
        bool trusted = self is not null && ReferenceEquals(t_agniReceiver, self) && ReferenceEquals(t_agniCaller, self.GetType().Assembly);
        t_agniReceiver = null;
        t_agniCaller = null;
        return trusted;
    }

    public static void Validate(object? value)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var waiting = new Stack<object?>();
        waiting.Push(value);
        while (waiting.TryPop(out object? current))
        {
            if (current is null || !visited.Add(current))
            {
                continue;
            }

            if (current is IAgniRangeBoundary record)
            {
                record.ValidateRanges();
            }

            if (TextBoundary.Describe(current) is { } node)
            {
                for (int i = node.Items.Count - 1; i >= 0; i--)
                {
                    waiting.Push(node.Items[i]);
                }
            }
        }
    }
}
