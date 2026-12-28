using System.Buffers;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using Agni.Runtime;

namespace Agni.Sql;

public abstract partial class SqlEngine
{
    public abstract string Kind { get; }

    public abstract string DriverPackage { get; }

    protected virtual DbProviderFactory FindFactory() => throw MissingDriver("factory");

    protected Exception MissingDriver(string member) =>
        Stop("CannotConnect", $"Install the database driver with agni add {DriverPackage}. The required driver member {member} is unavailable.");

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification =
        "The provider's BindDriver DynamicDependency attributes preserve the factory and every reflected member of a linked driver. This path loads a loose driver for ordinary .NET and Native AOT skips it.")]
    protected static bool LoadDriverFromOutput(Assembly owner, string package)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            return false;
        }

        string path = Path.Combine(AppContext.BaseDirectory, package + ".dll");
        if (!File.Exists(path))
        {
            return false;
        }

        AssemblyLoadContext? context = AssemblyLoadContext.GetLoadContext(owner);
        return context?.LoadFromAssemblyPath(path) is not null;
    }

    protected bool IsPackageType(object value) =>
        string.Equals(value.GetType().Assembly.GetName().Name, DriverPackage, StringComparison.Ordinal);

    protected abstract string Address(DatabaseDriver driver, string address, bool forReading);

    protected abstract bool SameTarget(string address, string other);

    protected const string TestMark = "agni_test_database";

    protected abstract string FindTestMark { get; }

    internal async Task<bool> IsTestDatabase(DbConnection connection, CancellationToken cancellationToken)
    {
        await using DbCommand look = connection.CreateCommand();
        look.CommandText = FindTestMark;
        await using DbDataReader found = await look.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await found.ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    public virtual CancellationTokenRegistration Interrupt(DbConnection connection, int seconds, CancellationToken cancellationToken) => default;

    protected virtual string ParameterMarker(int number) => $"@p{number}";

    protected virtual bool Offload => false;

    protected virtual bool QueueWriters => false;

    protected virtual int ReserveSeconds => 0;

    protected virtual bool AllowsNonFinite => false;

    protected virtual string? GuardRead => null;

    protected virtual string? RestoreRead => null;

    protected virtual bool IsEncryptionError(Exception exception) => false;

    protected virtual string? Classify(Exception exception, bool opening) => null;

    protected virtual string ErrorCode(Exception exception) => string.Empty;

    protected virtual Task ReleaseSavepoint(DbTransaction transaction, string mark, CancellationToken cancellationToken) =>
        transaction.ReleaseAsync(mark, cancellationToken);

    protected virtual object? ReadProviderValue(object value, string type) => (type, value) switch
    {
        ("Int", int number) => (long)number,
        ("Int", short number) => (long)number,
        ("Int", byte number) => (long)number,
        ("Bool", bool flag) => flag,
        _ => null,
    };

    protected virtual object? BindParameter(DbParameter parameter, string name, object? value)
    {
        parameter.ParameterName = name;
        if (value is long[] or string[])
        {
            parameter.DbType = DbType.String;
            return WriteArray(value);
        }

        return value;
    }

    private static string WriteArray(object value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var json = new Utf8JsonWriter(buffer);
        json.WriteStartArray();
        if (value is long[] numbers)
        {
            foreach (long number in numbers)
            {
                json.WriteNumberValue(number);
            }
        }
        else
        {
            foreach (string? text in (string[])value)
            {
                json.WriteStringValue(text);
            }
        }

        json.WriteEndArray();
        json.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    protected virtual async Task<long> CountChanges(DatabaseDriver driver, DbCommand command, CancellationToken cancellationToken)
    {
        int count = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return Changed(count);
    }

    protected virtual Task<long?> LoadMany(DatabaseDriver driver, DbConnection connection, DbTransaction transaction,
        LibraryCommand command, IReadOnlyList<object?[]> rows, long most, int seconds, CancellationToken cancellationToken) =>
        Task.FromResult<long?>(null);

    public Task<LibraryOpening> Open(IReadOnlyList<string> settings, bool testing, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Count == 1
            ? AgniDatabase.Open(this, settings[0], testing, cancellationToken)
            : Task.FromResult(new LibraryOpening(null, new LibraryFailure("NotAllowed", "The database library requires a saved description.")));
    }

    internal string ConnectionAddress(DatabaseDriver driver, string address, bool forReading) => Address(driver, address, forReading);

    internal bool SameDatabase(string address, string? other) =>
        other is not null && (address.Equals(other, StringComparison.Ordinal) || SameTarget(address, other));

    internal Task<T> Run<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
        Offload ? Task.Run(() => work(cancellationToken), CancellationToken.None) : work(cancellationToken);

    internal bool UsesWriterQueue => QueueWriters;

    internal int DriverSeconds(int seconds) => seconds + ReserveSeconds;

    internal bool AcceptsNonFinite => AllowsNonFinite;

    internal string? ReadGuard => GuardRead;

    internal string? ReadRestore => RestoreRead;

    internal bool EncryptionError(Exception exception) => IsEncryptionError(exception);

    internal string? FailureKind(Exception exception, bool opening) => Classify(exception, opening);

    internal string FailureCode(Exception exception) => ErrorCode(exception);

    internal Task Release(DbTransaction transaction, string mark, CancellationToken cancellationToken) => ReleaseSavepoint(transaction, mark, cancellationToken);

    internal object? ProviderValue(object value, string type) => ReadProviderValue(value, type);

    internal string Marker(int number) => ParameterMarker(number);

    internal DbProviderFactory LoadFactory() => FindFactory();

    internal bool IsPackageFactory(DbProviderFactory factory) => IsPackageType(factory);

    internal DbParameter Parameter(DbProviderFactory factory, string name, object? value)
    {
        DbParameter parameter = factory.CreateParameter() ?? throw new InvalidOperationException();
        parameter.Value = BindParameter(parameter, name, value) ?? DBNull.Value;
        return parameter;
    }

    internal Task<long> ExecuteCount(DatabaseDriver driver, DbCommand command, CancellationToken cancellationToken) =>
        CountChanges(driver, command, cancellationToken);

    internal Task<long?> TryLoadMany(DatabaseDriver driver, DbConnection connection, DbTransaction transaction,
        LibraryCommand command, IReadOnlyList<object?[]> rows, long most, int seconds, CancellationToken cancellationToken) =>
        LoadMany(driver, connection, transaction, command, rows, most, seconds, cancellationToken);

    protected (Uri Uri, string Database, string User, string Password) NetworkAddress(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme != Kind || uri.Host.Length == 0
            || uri.UserInfo.Split(':') is not [string user, string password] || uri.AbsolutePath.TrimStart('/').Length == 0
            || uri.Query.Length != 0 || uri.Fragment.Length != 0)
        {
            throw DatabaseErrors.Stop("NoAddress", $"Write the address as {Kind}://user:password@host:port/database.");
        }

        return (uri, Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Uri.UnescapeDataString(user), Uri.UnescapeDataString(password));
    }

    protected static bool SameNetworkTarget(string address, string other, int port, StringComparison names)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? one) || !Uri.TryCreate(other, UriKind.Absolute, out Uri? two))
        {
            return false;
        }

        return (one.IsLoopback && two.IsLoopback || one.IdnHost.Equals(two.IdnHost, StringComparison.OrdinalIgnoreCase))
            && (one.Port > 0 ? one.Port : port) == (two.Port > 0 ? two.Port : port)
            && Uri.UnescapeDataString(one.AbsolutePath).Trim('/').Equals(Uri.UnescapeDataString(two.AbsolutePath).Trim('/'),
                names);
    }

    protected static Exception Stop(string kind, string message) => DatabaseErrors.Stop(kind, message);

    protected static long Changed(long count) => count >= 0 ? count
        : throw DatabaseErrors.Stop("Other", "The database could not count the changed rows. Check the command.");

    protected internal static DbCommand Prepare(DbConnection connection, DbTransaction? transaction, string sent, int seconds)
    {
        DbCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sent;
        command.CommandTimeout = seconds;
        return command;
    }

    protected internal static void AddValues(DatabaseDriver driver, DbParameterCollection parameters, IReadOnlyList<object?> values)
    {
        for (int i = 0; i < values.Count; i++)
        {
            parameters.Add(driver.Parameter($"@p{i + 1}", values[i]));
        }
    }

    protected static bool CanLoad(IReadOnlyList<object?[]> rows, int columns)
    {
        if (rows.Count < 100 || columns == 0 || rows.Any(row => row.Length != columns))
        {
            return false;
        }

        for (int c = 0; c < columns; c++)
        {
            Type? type = null;
            foreach (object?[] row in rows)
            {
                if (row[c] is { } value)
                {
                    if (value is not (long or double or bool or string) || type is not null && type != value.GetType())
                    {
                        return false;
                    }

                    type = value.GetType();
                }
            }

            if (type is null)
            {
                return false;
            }
        }

        return true;
    }

}
