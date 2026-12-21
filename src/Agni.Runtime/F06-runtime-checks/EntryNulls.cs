namespace Agni.Runtime;

public static class EntryNulls
{
    public static void Check(object? value, string function, string parameter, SourceLocation location) =>
        TextBoundary.RepairGiven(value, function, parameter, location);
}
