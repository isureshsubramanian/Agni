using System.Data.Common;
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
            try
            {
                if (Drivers.TryGetValue(engine.Kind, out DbProviderFactory? driver))
                {
                    if (engine.IsPackageFactory(driver))
                    {
                        _ = engine.LoadFactory();
                    }

                    return new DatabaseDriver(engine, driver);
                }

                return new DatabaseDriver(engine, engine.LoadFactory());
            }
            catch (Exception error) when (error is IOException or TypeLoadException or TypeInitializationException or BadImageFormatException)
            {
                throw DatabaseErrors.Stop("CannotConnect", $"Install the database driver with agni add {engine.DriverPackage}. The driver could not be loaded.");
            }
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
