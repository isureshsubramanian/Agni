using Agni.Runtime;
using Agni.TestRunner;
using Agni.Tests.DatabaseGroup;

namespace Agni.Web.Tests.Groundwork;

internal static class SharedDatabase
{
    public static PretendDatabase Provider { get; } = new();

    public static async Task<AgniDatabase> Open()
    {
        DatabaseDriver.Use("postgresql", Provider);
        string? before = Environment.GetEnvironmentVariable("DATABASE_URL");
        Environment.SetEnvironmentVariable("DATABASE_URL", "postgresql://u:p@localhost/db");
        try
        {
            DatabaseOpening opening = await AgniDatabase.Open("postgresql", "{\"kind\":\"postgresql\",\"changeRecord\":true,\"commands\":[]}").ConfigureAwait(false);
            Check.True(!opening.Failed, opening.FailureMessage);
            return opening.Database;
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", before);
        }
    }
}
