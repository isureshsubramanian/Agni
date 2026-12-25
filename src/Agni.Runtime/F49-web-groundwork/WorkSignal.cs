namespace Agni.Runtime;

public sealed class WorkSignal
{
    private static readonly WorkSignal s_never = new();

    [ThreadStatic]
    private static WorkSignal? t_current;

    private volatile bool _on;

    internal WorkSignal()
    {
    }

    public static WorkSignal Current => t_current ?? s_never;

    public bool IsOn => _on;

    public static Exception End()
    {
        ContainedWork.Continue();
        return new InvalidOperationException("A stop signal was on outside the request that it belongs to.");
    }

    internal static void Use(WorkSignal? signal) => t_current = signal;

    internal void TurnOn() => _on = true;
}
