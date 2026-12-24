using System.Data.Common;

namespace Agni.Runtime;

public sealed class DatabaseDriver
{
    private DatabaseDriver(string engine, DbProviderFactory factory) => (Engine, Factory) = (engine, factory);

    public string Engine { get; }

    public DbProviderFactory Factory { get; }

    public static DatabaseDriver For(string engine) => throw new NotSupportedException();

    public static void Use(string engine, DbProviderFactory factory) => throw new NotSupportedException();

    public static Task<(DbConnection? Connection, DatabaseFailure? Failure)> Connect(string engine, string? address, CancellationToken cancellationToken) => throw new NotSupportedException();
}
