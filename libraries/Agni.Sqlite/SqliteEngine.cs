using System.Data.Common;
using System.Reflection;
using Agni.Sql;

namespace Agni.Sqlite;

public sealed partial class SqliteEngine : SqlEngine
{
    private SqliteEngine() { }

    public static SqliteEngine Instance { get; } = new();

    public override string Kind => "sqlite";

    public override string DriverPackage => "Microsoft.Data.Sqlite";

    protected override string DriverFactory => "Microsoft.Data.Sqlite.SqliteFactory";

    protected override string Address(DatabaseDriver driver, string address, bool forReading)
    {
        if (!address.StartsWith("sqlite:", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(address[7..]))
        {
            throw Stop("NoAddress", "Write the address as sqlite: followed by the path of the database file.");
        }

        string file = address[7..];
        if (file.StartsWith("//", StringComparison.Ordinal) || file.StartsWith(@"\\", StringComparison.Ordinal)
            || file.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            throw Stop("NoAddress", "Use a local SQLite database file path.");
        }

        return driver.ConnectionText(("Data Source", file), ("Mode", forReading ? "ReadOnly" : "ReadWrite"), ("Foreign Keys", true));
    }

    protected override bool SameTarget(string address, string other)
    {
        StringComparison names = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return address.StartsWith("sqlite:", StringComparison.Ordinal) && other.StartsWith("sqlite:", StringComparison.Ordinal)
            && RealFile(address[7..]).Equals(RealFile(other[7..]), names);
    }

    private static string RealFile(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            return File.Exists(full) ? File.ResolveLinkTarget(full, returnFinalTarget: true)?.FullName ?? full : full;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return path;
        }
    }

    protected override object? BindParameter(DbParameter parameter, string name, object? value) =>
        base.BindParameter(parameter, name, value is bool flag ? flag ? 1L : 0L : value);

    public override CancellationTokenRegistration Interrupt(DbConnection connection, int seconds, CancellationToken cancellationToken)
    {
        Type type = connection.GetType();
        type.GetProperty("DefaultTimeout")?.SetValue(connection, seconds);
        if (type.GetProperty("Handle")?.GetValue(connection) is not { } handle)
        {
            return default;
        }

        MethodInfo? interrupt = handle.GetType().Assembly.GetType("SQLitePCL.raw")?.GetMethod("sqlite3_interrupt");
        if (interrupt is null)
        {
            throw Stop("CannotConnect", "Install the SQLite driver with agni add Microsoft.Data.Sqlite.");
        }

        return cancellationToken.Register(() => interrupt.Invoke(null, [handle]));
    }

    protected override bool Offload => true;

    protected override bool QueueWriters => true;

    protected override object? ReadProviderValue(object value, string type) => (type, value) switch
    {
        ("Float", long number) when number is >= -(1L << 53) and <= (1L << 53) => (double)number,
        ("Bool", long number) when number is 0 or 1 => number == 1,
        _ => null,
    };

    protected override string? Classify(Exception exception, bool opening) =>
        exception is DbException && ErrorNumber(exception, "SqliteErrorCode") is >= 0 and int code ? Lite(code) : null;

    protected override string ErrorCode(Exception exception) =>
        exception is DbException && ErrorNumber(exception, "SqliteExtendedErrorCode") is >= 0 and int code ? $" Database code {code}." : string.Empty;

    private static string Lite(int code) => code switch
    {
        5 or 6 => "Blocked",
        8 or 23 => "NotAllowed",
        9 => "TimeLimit",
        14 or 26 => "CannotConnect",
        19 => "Refused",
        _ => "Other",
    };
}
