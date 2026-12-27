using System.Data;
using System.Data.Common;
using System.Reflection;
using Agni.Sql;

namespace Agni.SqlServer;

public sealed partial class SqlServerEngine : SqlEngine
{
    private SqlServerEngine() { }

    public static SqlServerEngine Instance { get; } = new();

    public override string Kind => "sqlserver";

    public override string DriverPackage => Package;

    protected override DbProviderFactory FindFactory() => Driver.Value.Factory;

    protected override string Address(DatabaseDriver driver, string address, bool forReading)
    {
        (Uri uri, string database, string user, string password) = NetworkAddress(address);
        return driver.ConnectionText(("Data Source", $"{uri.Host},{(uri.Port > 0 ? uri.Port : 1433)}"), ("Initial Catalog", database),
            ("User ID", user), ("Password", password), ("Encrypt", "True"), ("Trust Server Certificate", uri.IsLoopback),
            ("Connect Retry Count", 0), ("Max Pool Size", 20));
    }

    protected override string FindTestMark => $"select 1 from sys.tables where name = N'{TestMark}'";

    protected override bool SameTarget(string address, string other) =>
        SameNetworkTarget(address, other, 1433, StringComparison.OrdinalIgnoreCase);

    protected override object? BindParameter(DbParameter parameter, string name, object? value)
    {
        object? bound = base.BindParameter(parameter, name, value);
        if (bound is string text)
        {
            parameter.DbType = DbType.String;
            parameter.Size = value is string && text.Length <= 4000 ? 4000 : -1;
        }

        return bound;
    }

    protected override Task ReleaseSavepoint(DbTransaction transaction, string mark, CancellationToken cancellationToken) => Task.CompletedTask;

    protected override string? Classify(Exception exception, bool opening) =>
        ServerNumber(exception) is int number ? Server(number, opening) : null;

    protected override string ErrorCode(Exception exception) =>
        ServerNumber(exception) is int number ? $" Database code {number}." : string.Empty;

    private int? ServerNumber(Exception exception)
    {
        if (!IsPackageType(exception))
        {
            return null;
        }

        MethodInfo number = Driver.Value.Number;
        return number.DeclaringType!.IsInstanceOfType(exception) ? (int)number.Invoke(exception, null)! : null;
    }

    protected override int ReserveSeconds => 5;

    private static string Server(int number, bool opening) => number switch
    {
        -2 => "TimeLimit",
        1205 or 1222 or 3960 => "Blocked",
        229 or 230 or 262 or 3906 => "NotAllowed",
        18456 or 4060 => "CannotConnect",
        -2146893019 or -2146893022 or -2146762487 or -2146762481 => "NotEncrypted",
        515 or 547 or 2601 or 2627 or 2628 or 8152 or 220 or 8115 or 245 or 8114 => "Refused",
        596 or 6005 or 10053 or 10054 or 121 or 232 => "ConnectionLost",
        _ => opening ? "CannotConnect" : number is 0 or < 20 ? "ConnectionLost" : "Other",
    };

    protected override async Task<long> CountChanges(DatabaseDriver driver, DbCommand command, CancellationToken cancellationToken)
    {
        string sent = command.CommandText;
        command.CommandText = sent + "; set @agni_rows = @@rowcount;";
        DbParameter rows = driver.Parameter("@agni_rows", null);
        rows.DbType = DbType.Int64;
        rows.Direction = ParameterDirection.Output;
        command.Parameters.Add(rows);
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return Changed(rows.Value is long count ? count : -1);
        }
        finally
        {
            command.Parameters.Remove(rows);
            command.CommandText = sent;
        }
    }
}
