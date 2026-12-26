using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace Agni.Runtime;

public sealed partial class DatabaseDriver
{
    private static readonly Dictionary<string, DatabaseDriver> Drivers = new(StringComparer.Ordinal);

    private DatabaseDriver(string engine, DbProviderFactory factory) => (Engine, Factory) = (engine, factory);

    public string Engine { get; }

    public DbProviderFactory Factory { get; }

    public static DatabaseDriver For(string engine)
    {
        lock (Drivers)
        {
            if (Drivers.TryGetValue(engine, out DatabaseDriver? driver))
            {
                return driver;
            }

            (string package, string factory) = engine switch
            {
                "sqlite" => ("Microsoft.Data.Sqlite", "Microsoft.Data.Sqlite.SqliteFactory"),
                "postgresql" => ("Npgsql", "Npgsql.NpgsqlFactory"),
                "sqlserver" => ("Microsoft.Data.SqlClient", "Microsoft.Data.SqlClient.SqlClientFactory"),
                _ => throw DatabaseErrors.Stop("NotAllowed", "Choose a supported database engine."),
            };

            try
            {
                var name = new AssemblyName(package);
                AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(typeof(DatabaseDriver).Assembly)!;
                Assembly library = Load(context, name);
                if (library.GetType(factory, throwOnError: true)!.GetField("Instance")?.GetValue(null) is DbProviderFactory provider)
                {
                    return Drivers[engine] = new DatabaseDriver(engine, provider);
                }
            }
            catch (Exception error) when (error is IOException or TypeLoadException or TypeInitializationException or BadImageFormatException)
            {
            }

            throw DatabaseErrors.Stop("CannotConnect", $"Install the database driver with agni add {package}.");
        }
    }

    private static Assembly Load(AssemblyLoadContext context, AssemblyName name)
    {
        try
        {
            return context.LoadFromAssemblyName(name);
        }
        catch (FileNotFoundException)
        {
            string path = Path.Combine(AppContext.BaseDirectory, name.Name + ".dll");
            return context.LoadFromAssemblyPath(path);
        }
    }

    public static void Use(string engine, DbProviderFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (Drivers)
        {
            Drivers[engine] = new DatabaseDriver(engine, factory);
        }
    }

    public static async Task<(DbConnection? Connection, DatabaseFailure? Failure)> Connect(string engine, string? address, CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                return (null, new("NoAddress", "Set the database address before connecting."));
            }

            DatabaseDriver driver = For(engine);
            string text = driver.Address(address, readOnly: false);
            if (engine == "sqlite" && HoldsSomethingElse(address[7..]))
            {
                return (null, DatabaseErrors.NoSqliteFile());
            }

            return (await driver.OpenConnection(text, cancellationToken).ConfigureAwait(false), null);
        }
        catch (Exception error) when (DatabaseErrors.Known(error))
        {
            return (null, DatabaseErrors.From(error, cancellationToken, opening: true));
        }
    }

    private static bool HoldsSomethingElse(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] start = new byte[16];
            int read = file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
            return read > 0 && !start.AsSpan().SequenceEqual("SQLite format 3\0"u8);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal string Marker(int number) => Engine == "postgresql" ? $"${number}" : $"@p{number}";

    internal string Address(string address, bool readOnly)
    {
        if (Engine == "sqlite")
        {
            if (!address.StartsWith("sqlite:", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(address[7..]))
            {
                throw DatabaseErrors.Stop("NoAddress", "Write the address as sqlite: followed by the path of the database file.");
            }

            string file = address[7..];
            if (file.StartsWith("//", StringComparison.Ordinal) || file.StartsWith(@"\\", StringComparison.Ordinal)
                || file.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                throw DatabaseErrors.Stop("NoAddress", "Use a local SQLite database file path.");
            }

            return Text(("Data Source", file), ("Mode", readOnly ? "ReadOnly" : "ReadWrite"), ("Foreign Keys", true));
        }

        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme != Engine || uri.Host.Length == 0
            || uri.UserInfo.Split(':') is not [string user, string password] || uri.AbsolutePath.TrimStart('/').Length == 0
            || uri.Query.Length != 0 || uri.Fragment.Length != 0)
        {
            throw DatabaseErrors.Stop("NoAddress", $"Write the address as {Engine}://user:password@host:port/database.");
        }

        string database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        user = Uri.UnescapeDataString(user);
        password = Uri.UnescapeDataString(password);
        if (Engine == "postgresql")
        {
            List<(string, object)> parts =
            [
                ("Host", uri.IdnHost), ("Port", uri.Port > 0 ? uri.Port : 5432), ("Database", database),
                ("Username", user), ("Password", password), ("SSL Mode", uri.IsLoopback ? "Prefer" : "VerifyFull"),
                ("Maximum Pool Size", 20), ("Max Auto Prepare", 100), ("Auto Prepare Min Usages", 2), ("Include Error Detail", false),
            ];
            if (readOnly)
            {
                parts.Add(("Options", "-c default_transaction_read_only=on"));
            }

            return Text([.. parts]);
        }

        return Text(("Data Source", $"{uri.Host},{(uri.Port > 0 ? uri.Port : 1433)}"), ("Initial Catalog", database),
            ("User ID", user), ("Password", password), ("Encrypt", "True"), ("Trust Server Certificate", uri.IsLoopback),
            ("Connect Retry Count", 0), ("Max Pool Size", 40));
    }

    internal static bool SameDatabase(string engine, string address, string? other)
    {
        if (other is null)
        {
            return false;
        }

        if (address.Equals(other, StringComparison.Ordinal))
        {
            return true;
        }

        if (engine == "sqlite")
        {
            StringComparison names = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return address.StartsWith("sqlite:", StringComparison.Ordinal) && other.StartsWith("sqlite:", StringComparison.Ordinal)
                && RealFile(address[7..]).Equals(RealFile(other[7..]), names);
        }

        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? one) || !Uri.TryCreate(other, UriKind.Absolute, out Uri? two))
        {
            return false;
        }

        int port = engine == "postgresql" ? 5432 : 1433;
        return (one.IsLoopback && two.IsLoopback || one.IdnHost.Equals(two.IdnHost, StringComparison.OrdinalIgnoreCase))
            && (one.Port > 0 ? one.Port : port) == (two.Port > 0 ? two.Port : port)
            && Uri.UnescapeDataString(one.AbsolutePath).Trim('/').Equals(Uri.UnescapeDataString(two.AbsolutePath).Trim('/'),
                engine == "postgresql" ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    private static string RealFile(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            return File.Exists(full) ? File.ResolveLinkTarget(full, returnFinalTarget: true)?.FullName ?? full : full;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return path;
        }
    }

    private string Text(params (string Key, object Value)[] parts)
    {
        DbConnectionStringBuilder builder = Factory.CreateConnectionStringBuilder() ?? new();
        foreach ((string key, object value) in parts)
        {
            builder[key] = value;
        }

        return builder.ConnectionString;
    }

    internal async Task<DbConnection> OpenConnection(string text, CancellationToken stop)
    {
        DbConnection connection = Factory.CreateConnection() ?? throw new InvalidOperationException();
        try
        {
            connection.ConnectionString = text;
            await connection.OpenAsync(stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            return connection;
        }
        catch
        {
            await DatabaseErrors.Dispose(connection).ConfigureAwait(false);
            throw;
        }
    }

    internal DbParameter Parameter(string name, object? value)
    {
        DbParameter parameter = Factory.CreateParameter() ?? throw new InvalidOperationException();
        if (Engine != "postgresql")
        {
            parameter.ParameterName = name;
        }

        if (Engine == "sqlite" && value is bool flag)
        {
            value = flag ? 1L : 0L;
        }

        if (Engine != "postgresql" && value is long[] or string[])
        {
            value = JsonSerializer.Serialize(value);
            parameter.DbType = DbType.String;
            if (Engine == "sqlserver")
            {
                parameter.Size = -1;
            }
        }
        else if (Engine == "sqlserver" && value is string text)
        {
            parameter.DbType = DbType.String;
            parameter.Size = text.Length <= 4000 ? 4000 : -1;
        }

        if (Engine == "postgresql" && value is long whole && parameter.GetType().GetProperty("NpgsqlDbType") is { } kind)
        {
            value = whole.ToString(CultureInfo.InvariantCulture);
            kind.SetValue(parameter, Enum.Parse(kind.PropertyType, "Unknown"));
        }

        parameter.Value = value ?? DBNull.Value;
        return parameter;
    }

    internal StatementInterrupt? Interrupt(DbConnection connection, CancellationToken stop)
    {
        if (Engine != "sqlite")
        {
            return null;
        }

        Type type = connection.GetType();
        type.GetProperty("DefaultTimeout")?.SetValue(connection, BusyDatabase.DriverSeconds);
        if (type.GetProperty("Handle")?.GetValue(connection) is not { } handle)
        {
            return null;
        }

        MethodInfo? interrupt = handle.GetType().Assembly.GetType("SQLitePCL.raw")?.GetMethod("sqlite3_interrupt");
        if (interrupt is null)
        {
            throw DatabaseErrors.Stop("CannotConnect", "Install the SQLite driver with agni add Microsoft.Data.Sqlite.");
        }

        return new StatementInterrupt(() => interrupt.Invoke(null, [handle]), stop);
    }
}
