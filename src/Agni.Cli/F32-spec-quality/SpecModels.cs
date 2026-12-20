using Agni.Lock;

namespace Agni.Cli;

public static class SpecModels
{
    private static readonly AsyncLocal<IReadOnlyList<IModelConnection>?> Chosen = new();

    public static IDisposable UseOnly(IReadOnlyList<IModelConnection> connections)
    {
        ArgumentNullException.ThrowIfNull(connections);
        IReadOnlyList<IModelConnection>? previous = Chosen.Value;
        Chosen.Value = [.. connections];
        return new Restore(previous);
    }

    internal static IReadOnlyList<IModelConnection> Current() => Chosen.Value ?? ModelConnections.FromEnvironment();

    private sealed class Restore(IReadOnlyList<IModelConnection>? previous) : IDisposable
    {
        public void Dispose() => Chosen.Value = previous;
    }
}
