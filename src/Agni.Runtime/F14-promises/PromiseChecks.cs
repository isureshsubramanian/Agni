namespace Agni.Runtime;

public static class PromiseChecks
{
    public static string RequiresDetails(string function, string promise) =>
        "the caller broke the promise " + promise + " of " + function;

    public static string EnsuresDetails(string function, string promise) =>
        function + " broke its promise " + promise;

    public static string InvariantDetails(string function, string promise) =>
        "a loop in " + function + " broke its promise " + promise;

    public static void Invariant(bool kept, string function, string promise, SourceLocation location)
    {
        if (!kept)
        {
            ProgramStop.Stop(StopKind.InvariantBroken, location, InvariantDetails(function, promise));
        }
    }

    public static void Requires(bool kept, string function, string promise, SourceLocation location)
    {
        if (!kept)
        {
            ProgramStop.Stop(StopKind.RequiresBroken, location, RequiresDetails(function, promise));
        }
    }

    public static void Ensures(bool kept, string function, string promise, SourceLocation location)
    {
        if (!kept)
        {
            ProgramStop.Stop(StopKind.EnsuresBroken, location, EnsuresDetails(function, promise));
        }
    }
}
