using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using Agni.Sql;

namespace Agni.Postgres;

public sealed partial class PostgresEngine : SqlEngine
{
    private PostgresEngine() { }

    public static PostgresEngine Instance { get; } = new();

    public override string Kind => "postgresql";

    private const string Package = "Npgsql";
    private const string FactoryType = "Npgsql.NpgsqlFactory";
    private const string ParameterType = "Npgsql.NpgsqlParameter";
    private const string ParameterKind = "NpgsqlTypes.NpgsqlDbType";
    private const string ExceptionType = "Npgsql.PostgresException";
    private const string InstanceField = "Instance";
    private const string KindSetter = "set_NpgsqlDbType";
    private const string UnknownKind = "Unknown";
    private const string StateGetter = "get_SqlState";

    private static readonly Lazy<DriverMembers> Driver = new(() => Instance.BindDriver());

    public override string DriverPackage => Package;

    protected override DbProviderFactory FindFactory() => Driver.Value.Factory;

    [DynamicDependency(InstanceField, FactoryType, Package)]
    [DynamicDependency(KindSetter + "(" + ParameterKind + ")", ParameterType, Package)]
    [DynamicDependency(UnknownKind, ParameterKind, Package)]
    [DynamicDependency(StateGetter + "()", ExceptionType, Package)]
    private DriverMembers BindDriver()
    {
        Type? factoryType = Type.GetType(FactoryType + ", " + Package);
        if (factoryType is null && LoadDriverFromOutput(typeof(PostgresEngine).Assembly, Package))
        {
            factoryType = Type.GetType(FactoryType + ", " + Package);
        }

        var factory = factoryType?.GetField(InstanceField, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as DbProviderFactory
            ?? throw MissingDriver(FactoryType + "." + InstanceField);
        Type kind = Type.GetType(ParameterKind + ", " + Package) ?? throw MissingDriver(ParameterKind);
        object unknown = kind.GetField(UnknownKind, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) ?? throw MissingDriver(UnknownKind);
        MethodInfo setter = Type.GetType(ParameterType + ", " + Package)
            ?.GetMethod(KindSetter, [kind]) ?? throw MissingDriver(KindSetter);
        _ = Type.GetType(ExceptionType + ", " + Package)
            ?.GetMethod(StateGetter, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, Type.EmptyTypes)
            ?? throw MissingDriver(StateGetter);
        return new(factory, setter, unknown);
    }

    private sealed record DriverMembers(DbProviderFactory Factory, MethodInfo SetKind, object Unknown);

    protected override string Address(DatabaseDriver driver, string address, bool forReading)
    {
        (Uri uri, string database, string user, string password) = NetworkAddress(address);
        List<(string, object)> parts =
        [
            ("Host", uri.IdnHost), ("Port", uri.Port > 0 ? uri.Port : 5432), ("Database", database),
            ("Username", user), ("Password", password), ("SSL Mode", uri.IsLoopback ? "Prefer" : "VerifyFull"),
            ("Maximum Pool Size", 20), ("Max Auto Prepare", 100), ("Auto Prepare Min Usages", 2), ("Include Error Detail", false),
        ];
        if (forReading)
        {
            parts.Add(("Options", "-c default_transaction_read_only=on"));
        }

        return driver.ConnectionText([.. parts]);
    }

    protected override string FindTestMark =>
        $"select 1 from pg_catalog.pg_class where relname = '{TestMark}' and relkind in ('r', 'p') and relpersistence <> 't'";

    protected override bool SameTarget(string address, string other) =>
        SameNetworkTarget(address, other, 5432, StringComparison.Ordinal);

    protected override object? BindParameter(DbParameter parameter, string name, object? value)
    {
        if (value is long whole && IsPackageType(parameter))
        {
            DriverMembers members = Driver.Value;
            members.SetKind.Invoke(parameter, [members.Unknown]);
            return whole.ToString(CultureInfo.InvariantCulture);
        }

        return value;
    }

    protected override string ParameterMarker(int number) => $"${number}";

    protected override bool AllowsNonFinite => true;

    protected override string? GuardRead => "savepoint agni_look; set local transaction_read_only = on";

    protected override string? RestoreRead => "rollback to savepoint agni_look; release savepoint agni_look";

    protected override bool IsEncryptionError(Exception exception) =>
        exception.GetType().Namespace == "Npgsql" && exception.Message.Contains("SSL", StringComparison.OrdinalIgnoreCase);

    protected override string? Classify(Exception exception, bool opening) => State(exception) is { } state ? Postgres(state) : null;

    protected override string ErrorCode(Exception exception) => State(exception) is { } state ? $" Database code {state}." : string.Empty;

    private static string? State(Exception exception) =>
        exception is DbException { SqlState: { Length: > 0 } state } && exception.GetType().Namespace == "Npgsql" ? state : null;

    private static string Postgres(string state) => state switch
    {
        "57014" => "TimeLimit",
        "40P01" or "40001" or "55P03" => "Blocked",
        "42501" or "25006" => "NotAllowed",
        "28P01" or "28000" or "3D000" => "CannotConnect",
        "57P01" or "57P02" or "57P03" => "ConnectionLost",
        _ when state.StartsWith("23", StringComparison.Ordinal) || state.StartsWith("22", StringComparison.Ordinal) => "Refused",
        _ when state.StartsWith("08", StringComparison.Ordinal) => "ConnectionLost",
        _ => "Other",
    };
}
