namespace Agni.Runtime;

public static class KeeperChecks
{
    public static string MadeDetails(string keeper, string promise) =>
        "a new " + keeper + " broke its promise " + promise;

    public static string VisitDetails(string keeper, string promise) =>
        "a visit to " + keeper + " broke its promise " + promise;

    public static void Made(bool kept, string keeper, string promise, SourceLocation location)
    {
        if (!kept)
        {
            ProgramStop.Stop(StopKind.InvariantBroken, location, MadeDetails(keeper, promise));
        }
    }

    public static void Visit(bool kept, string keeper, string promise, SourceLocation location)
    {
        if (!kept)
        {
            ProgramStop.Stop(StopKind.InvariantBroken, location, VisitDetails(keeper, promise));
        }
    }
}
