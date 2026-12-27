using System.Data.Common;
using System.Reflection;
using System.Runtime.Loader;
using Agni.Runtime;

namespace Agni.Sql;

public sealed partial class DatabaseDriver
{
    private static readonly Dictionary<string, DbProviderFactory> Drivers = new(StringComparer.Ordinal);

    private DatabaseDriver(SqlEngine engine, DbProviderFactory factory) => (Engine, Factory) = (engine, factory);

    public SqlEngine Engine { get; }

    public DbProviderFactory Factory { get; }

    public static DatabaseDriver For(SqlEngine engine)
    {
        lock (Drivers)
        {
            if (Drivers.TryGetValue(engine.Kind, out DbProviderFactory? driver))
            {
                return new DatabaseDriver(engine, driver);
            }

            string package = engine.DriverPackage;
            try
            {
                var name = new AssemblyName(package);
                AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(typeof(DatabaseDriver).Assembly)!;
                Assembly library = Load(context, name);
                if (library.GetType(engine.FactoryType, throwOnError: true)!.GetField("Instance")?.GetValue(null) is DbProviderFactory provider)
                {
                    Drivers[engine.Kind] = provider;
                    return new DatabaseDriver(engine, provider);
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
            Drivers[engine] = factory;
        }
    }

    public static async Task<(DbConnection? Connection, LibraryFailure? Failure)> Connect(SqlEngine engine, string? address, CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                return (null, new("NoAddress", "Set the database address before connecting."));
            }

            DatabaseDriver driver = For(engine);
            string text = driver.Address(address, readOnly: false);
            return (await driver.OpenConnection(text, cancellationToken).ConfigureAwait(false), null);
        }
        catch (Exception error) when (DatabaseErrors.Known(error))
        {
            return (null, DatabaseErrors.From(engine, error, cancellationToken, opening: true));
        }
    }

    internal string Marker(int number) => Engine.Marker(number);

    internal string Address(string address, bool readOnly) => Engine.ConnectionAddress(this, address, readOnly);

    internal CancellationTokenRegistration Interrupt(DbConnection connection, int seconds, CancellationToken stop) =>
        Engine.Interrupt(connection, seconds, stop);

    public string ConnectionText(params (string Key, object Value)[] parts)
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

    public DbParameter Parameter(string name, object? value) => Engine.Parameter(Factory, name, value);
}
