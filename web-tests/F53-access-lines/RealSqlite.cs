using System.Data.Common;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Agni.TestRunner;

namespace Agni.Web.Tests.Lines;

internal static partial class RealSqlite
{
    private static readonly Lazy<DbProviderFactory> s_factory = new(Load);

    public static DbProviderFactory Factory => s_factory.Value;

    private static DbProviderFactory Load()
    {
        string packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } given
            ? given
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        string rid = (OperatingSystem.IsWindows() ? "win-" : OperatingSystem.IsMacOS() ? "osx-" : "linux-") + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        string native = OperatingSystem.IsWindows() ? "e_sqlite3.dll" : OperatingSystem.IsMacOS() ? "libe_sqlite3.dylib" : "libe_sqlite3.so";
        foreach (string folder in Versions(Path.Combine(packages, "microsoft.data.sqlite.core")))
        {
            string sqlite = Path.Combine(folder, "lib", "net8.0", "Microsoft.Data.Sqlite.dll");
            string[] specs = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.nuspec") : [];
            if (!File.Exists(sqlite) || specs.Length == 0 || CoreVersion().Match(File.ReadAllText(specs[0])) is not { Success: true } match)
            {
                continue;
            }

            string version = match.Groups[1].Value;
            string core = Path.Combine(packages, "sqlitepclraw.core", version, "lib", "netstandard2.0", "SQLitePCLRaw.core.dll");
            string provider = Path.Combine(packages, "sqlitepclraw.provider.e_sqlite3", version, "lib", "net6.0", "SQLitePCLRaw.provider.e_sqlite3.dll");
            string batteries = Path.Combine(packages, "sqlitepclraw.bundle_e_sqlite3", version, "lib", "netstandard2.0", "SQLitePCLRaw.batteries_v2.dll");
            string library = Path.Combine(packages, "sqlitepclraw.lib.e_sqlite3", version, "runtimes", rid, "native", native);
            if (!new[] { core, provider, batteries, library }.All(File.Exists))
            {
                continue;
            }

            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Microsoft.Data.Sqlite"] = sqlite,
                ["SQLitePCLRaw.core"] = core,
                ["SQLitePCLRaw.provider.e_sqlite3"] = provider,
                ["SQLitePCLRaw.batteries_v2"] = batteries,
            };
            AssemblyLoadContext.Default.Resolving += (context, name) =>
                name.Name is { } wanted && paths.TryGetValue(wanted, out string? path) ? context.LoadFromAssemblyPath(path) : null;
            Assembly providerAssembly = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("SQLitePCLRaw.provider.e_sqlite3"));
            NativeLibrary.SetDllImportResolver(providerAssembly, (name, _, _) => name == "e_sqlite3" ? NativeLibrary.Load(library) : IntPtr.Zero);
            Assembly driver = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("Microsoft.Data.Sqlite"));
            return (DbProviderFactory)driver.GetType("Microsoft.Data.Sqlite.SqliteFactory", throwOnError: true)!.GetField("Instance")!.GetValue(null)!;
        }

        throw new CheckFailedException($"This test runs a real SQLite file. Restore Microsoft.Data.Sqlite.Core and SQLitePCLRaw.bundle_e_sqlite3 for {rid} into {packages}, for example with any project that uses them.");
    }

    private static IEnumerable<string> Versions(string folder) =>
        Directory.Exists(folder)
            ? Directory.GetDirectories(folder).OrderByDescending(static path => Version.TryParse(Path.GetFileName(path).Split('-')[0], out Version? version) ? version : new Version(0, 0))
            : [];

    public static void ReleaseFiles() =>
        Factory.GetType().Assembly.GetType("Microsoft.Data.Sqlite.SqliteConnection", throwOnError: true)!.GetMethod("ClearAllPools", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);

    public static async Task RunAsync(string file, CancellationToken cancellationToken, params string[] statements)
    {
        await using DbConnection connection = Factory.CreateConnection()!;
        connection.ConnectionString = "Data Source=" + file;
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        foreach (string statement in statements)
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task<long> CountAsync(string file, string sql, CancellationToken cancellationToken)
    {
        await using DbConnection connection = Factory.CreateConnection()!;
        connection.ConnectionString = "Data Source=" + file;
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
    }

    [GeneratedRegex("id=\"SQLitePCLRaw.core\" version=\"\\[?([0-9.]+)")]
    private static partial Regex CoreVersion();
}
