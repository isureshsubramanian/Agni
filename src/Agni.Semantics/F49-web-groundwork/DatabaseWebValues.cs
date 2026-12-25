using Agni.Runtime;

namespace Agni.Semantics;

internal static class DatabaseWebValues
{
    public static bool Fits(string wanted, string actual) =>
        string.Equals(wanted, actual, StringComparison.Ordinal)
        || (string.Equals(wanted, AgniType.Text.Name, StringComparison.Ordinal) && actual is WebValueChecks.Date or WebValueChecks.Moment);

    public static string? OwnType(DatabaseEngine engine, string bare) => (engine, bare) switch
    {
        (DatabaseEngine.Postgres, "date") => WebValueChecks.Date,
        (DatabaseEngine.Postgres, "timestamp with time zone") => WebValueChecks.Moment,
        (DatabaseEngine.SqlServer, "date") => WebValueChecks.Date,
        (DatabaseEngine.SqlServer, "datetimeoffset") => WebValueChecks.Moment,
        _ => null,
    };
}
