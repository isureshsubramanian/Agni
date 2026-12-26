using System.Data.Common;
using System.Reflection;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Tests.DatabaseGroup;

namespace Agni.Web.Tests.Groundwork;

internal static class SharedDatabase
{
    public static PretendDatabase Provider { get; } = new();

    private static (DbProviderFactory? Provider, string Address) s_opened;

    public static Task<AgniDatabase> Open() => OpenAsync("postgresql", Provider, "postgresql://u:p@localhost/db");

    public static async Task<AgniDatabase> OpenAsync(string engine, DbProviderFactory provider, string address)
    {
        DatabaseDriver.Use(engine, provider);
        if (s_opened != (provider, address))
        {
            FieldInfo kept = typeof(AgniDatabase).GetField("opened", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new CheckFailedException("AgniDatabase keeps its open database somewhere else now.");
            kept.SetValue(null, null);
            s_opened = (provider, address);
        }

        string? before = Environment.GetEnvironmentVariable("DATABASE_URL");
        Environment.SetEnvironmentVariable("DATABASE_URL", address);
        try
        {
            DatabaseOpening opening = await AgniDatabase.Open(engine, "{\"kind\":\"" + engine + "\",\"changeRecord\":true,\"commands\":[]}").ConfigureAwait(false);
            Check.True(!opening.Failed, opening.FailureMessage);
            return opening.Database;
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", before);
        }
    }
}
