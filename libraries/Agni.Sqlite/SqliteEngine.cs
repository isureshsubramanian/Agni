using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Agni.Sql;

namespace Agni.Sqlite;

public sealed partial class SqliteEngine : SqlEngine
{
    private SqliteEngine() { }

    public static SqliteEngine Instance { get; } = new();

    public override string Kind => "sqlite";

    private const string Package = "Microsoft.Data.Sqlite";
    private const string FactoryType = "Microsoft.Data.Sqlite.SqliteFactory";
    private const string ConnectionType = "Microsoft.Data.Sqlite.SqliteConnection";
    private const string ExceptionType = "Microsoft.Data.Sqlite.SqliteException";
    private const string RawPackage = "SQLitePCLRaw.core";
    private const string RawType = "SQLitePCL.raw";
    private const string InstanceField = "Instance";
    private const string TimeoutSetter = "set_DefaultTimeout";
    private const string HandleGetter = "get_Handle";
    private const string InterruptMethod = "sqlite3_interrupt";
    private const string CodeGetter = "get_SqliteErrorCode";
    private const string ExtendedCodeGetter = "get_SqliteExtendedErrorCode";

    private static readonly Lazy<DriverMembers> Driver = new(() => Instance.BindDriver());

    public override string DriverPackage => Package;

    protected override DbProviderFactory FindFactory() => Driver.Value.Factory;

    [DynamicDependency(InstanceField, FactoryType, Package)]
    [DynamicDependency(TimeoutSetter + "(System.Int32)", ConnectionType, Package)]
    [DynamicDependency(HandleGetter + "()", ConnectionType, Package)]
    [DynamicDependency(InterruptMethod + "(SQLitePCL.sqlite3)", RawType, RawPackage)]
    [DynamicDependency(CodeGetter + "()", ExceptionType, Package)]
    [DynamicDependency(ExtendedCodeGetter + "()", ExceptionType, Package)]
    private DriverMembers BindDriver()
    {
        Type? factoryType = Type.GetType(FactoryType + ", " + Package);
        if (factoryType is null && LoadDriverFromOutput(typeof(SqliteEngine).Assembly, Package))
        {
            factoryType = Type.GetType(FactoryType + ", " + Package);
        }

        var factory = factoryType?.GetField(InstanceField, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as DbProviderFactory
            ?? throw MissingDriver(FactoryType + "." + InstanceField);
        Type? connection = Type.GetType(ConnectionType + ", " + Package);
        MethodInfo timeout = connection?.GetMethod(TimeoutSetter, [typeof(int)]) ?? throw MissingDriver(TimeoutSetter);
        MethodInfo handle = connection?.GetMethod(HandleGetter, Type.EmptyTypes) ?? throw MissingDriver(HandleGetter);
        MethodInfo interrupt = Type.GetType(RawType + ", " + RawPackage)
            ?.GetMethod(InterruptMethod, BindingFlags.Public | BindingFlags.Static, [handle.ReturnType]) ?? throw MissingDriver(InterruptMethod);
        Type? exception = Type.GetType(ExceptionType + ", " + Package);
        MethodInfo code = exception?.GetMethod(CodeGetter, Type.EmptyTypes) ?? throw MissingDriver(CodeGetter);
        MethodInfo extended = exception?.GetMethod(ExtendedCodeGetter, Type.EmptyTypes) ?? throw MissingDriver(ExtendedCodeGetter);
        return new(factory, timeout, handle, interrupt, code, extended);
    }

    private sealed record DriverMembers(DbProviderFactory Factory, MethodInfo Timeout, MethodInfo Handle,
        MethodInfo Interrupt, MethodInfo Code, MethodInfo ExtendedCode);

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

    protected override string FindTestMark =>
        $"select 1 from main.sqlite_master where type = 'table' and name = '{TestMark}' collate nocase";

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
        if (!IsPackageType(connection))
        {
            return default;
        }

        DriverMembers members = Driver.Value;
        members.Timeout.Invoke(connection, [seconds]);
        object handle = members.Handle.Invoke(connection, null) ?? throw MissingDriver(HandleGetter);
        return cancellationToken.Register(() => members.Interrupt.Invoke(null, [handle]));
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
        exception is DbException databaseError && PrimaryCode(databaseError) is >= 0 and int code ? Lite(code) : null;

    protected override string ErrorCode(Exception exception) =>
        IsPackageType(exception) && Driver.Value.ExtendedCode.DeclaringType!.IsInstanceOfType(exception)
            ? $" Database code {(int)Driver.Value.ExtendedCode.Invoke(exception, null)!}."
            : string.Empty;

    private int PrimaryCode(DbException exception)
    {
        if (!IsPackageType(exception))
        {
            return exception.ErrorCode;
        }

        MethodInfo code = Driver.Value.Code;
        return code.DeclaringType!.IsInstanceOfType(exception) ? (int)code.Invoke(exception, null)! : -1;
    }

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
