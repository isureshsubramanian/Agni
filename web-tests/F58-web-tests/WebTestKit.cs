using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Web.Access;
using Agni.Web.Tests.Lines;

namespace Agni.Web.Tests.WebTesting;

internal sealed class WebTestKit : IDisposable
{
    public const string Calls = "https://rates.example.com, https://mail.example.com";

    public const string Toml = "name = \"shop\"\n\n[web]\ncalls = \"" + Calls + "\"\n\n[database]\nkind = \"sqlite\"\nchanges = true\n";

    private static readonly string[] s_tables =
    [
        "create table notes (id integer primary key, person_id integer not null, text text not null)",
        "create table outbox (id integer primary key, kind text not null, to_address text not null, subject text not null, body text not null)",
        "create table agni_changes (at_ms bigint not null, command text not null, rows_changed bigint not null, changed_by text not null)",
        "insert into agni_people (person_id, account_name, password_hash, sealed_phone, last_phone_step, credential_version, challenge_version, created_at)"
            + " values ('0123456789abcdef0123456789abcdef', 'old@example.com', 'x', 'x', -1, 'a', 'a', 1)",
        "insert into notes (person_id, text) values (1, 'kept')",
    ];

    private AssemblyLoadContext? _context;

    private WebTestKit(string folder) => Folder = folder;

    public string Folder { get; }

    public string Main => Path.Combine(Folder, "main.agni");

    public string Database => Path.Combine(Folder, "shop.db");

    public static string Root => ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder of this machine was not found.");

    public static TargetProfile Profile => TargetProfiles.Default.WithWeb(Calls.Split(", "));

    public static string Sample(string name)
    {
        using Stream stream = typeof(WebTestKit).Assembly.GetManifestResourceStream("F58/" + name + ".agni")
            ?? throw new CheckFailedException("The sample " + name + ".agni is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    public static async Task<WebTestKit> OpenAsync(string name, string source, CancellationToken cancellationToken, string toml = Toml)
    {
        string root = FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!;
        var kit = new WebTestKit(Directory.CreateDirectory(Path.Combine(root, "artifacts", "web-memory-tests", name + "-" + Guid.NewGuid().ToString("N"))).FullName);
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "agni.toml"), toml, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(kit.Main, source, cancellationToken).ConfigureAwait(false);
        return kit;
    }

    public static async Task<string[]> ErrorsAsync(string source, bool web, CancellationToken cancellationToken)
    {
        CheckedFile file = await ForeignCheck.CheckAsync(Parser.Parse(new SourceFile("shop.agni", source)), web ? Profile : TargetProfiles.Default, Root, cancellationToken,
            new DatabaseSettings(DatabaseEngine.Sqlite, Changes: true, null)).ConfigureAwait(false);
        return [.. file.AllDiagnostics.Where(static d => d.Severity == Severity.Error).Select(static d => d.Code + " " + d.Message)];
    }

    public async Task CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        await RealSqlite.RunAsync(Database, cancellationToken, [AccessTables.Script(AccessDatabase.Sqlite), .. s_tables]).ConfigureAwait(false);
        DatabaseDriver.Use("sqlite", RealSqlite.Factory);
        (int code, string output) = await WithSettingAsync("DATABASE_URL", () => ToolAsync(cancellationToken, "database", "check", Main)).ConfigureAwait(false);
        Check.Equal(0, code, output);
    }

    public static async Task<(int Code, string Output)> ToolAsync(CancellationToken cancellationToken, params string[] arguments)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        int code = await AgniCommandLine.RunAsync(arguments, output, output, cancellationToken).ConfigureAwait(false);
        return (code, output.ToString().ReplaceLineEndings("\n"));
    }

    public async Task<TestBuild> BuildTestsAsync(CancellationToken cancellationToken)
    {
        string saved = Path.Combine(Folder, DatabaseDescription.FileName);
        DatabaseDescription? description = File.Exists(saved)
            ? DatabaseDescription.Read(await File.ReadAllTextAsync(saved, cancellationToken).ConfigureAwait(false)).Description
            : null;
        string source = await File.ReadAllTextAsync(Main, cancellationToken).ConfigureAwait(false);
        Agni.Semantics.CheckedProgram program = await AgniCompiler.LoadProgramAsync(new SourceFile(Main, source), Profile, Root, cancellationToken,
            databaseSettings: new DatabaseSettings(DatabaseEngine.Sqlite, Changes: true, description)).ConfigureAwait(false);
        TestBuild build = await AgniTestCompiler.CompileAsync(program, Main, Path.Combine(Folder, "bin"), Profile, Root, typeof(CheckedInt).Assembly.Location, cancellationToken).ConfigureAwait(false);
        Check.True(!build.Refused, DiagnosticText.Format([.. build.Diagnostics]) + string.Join("\n", build.Problems));
        return build;
    }

    public async Task<string[]> RunTestsAsync(TestBuild build, CancellationToken cancellationToken)
    {
        _context ??= new Isolated([typeof(AgniDatabase).Assembly.Location, typeof(WebSite).Assembly.Location, typeof(WebTests).Assembly.Location, typeof(WebTestKit).Assembly.Location]);
        Assembly tests = _context.LoadFromAssemblyName(typeof(WebTestKit).Assembly.GetName());
        using var image = new MemoryStream(await File.ReadAllBytesAsync(build.Files!.ProgramPath, cancellationToken).ConfigureAwait(false));
        Assembly program = _context.LoadFromStream(image);
        MethodInfo run = tests.GetType(typeof(WebTestDriver).FullName!, throwOnError: true)!.GetMethod(nameof(WebTestDriver.RunAsync))!;
        return await WithSettingAsync("DATABASE_TEST_URL",
            () => ((Task<string[]>)run.Invoke(null, [program, File.Exists(Database) ? RealSqlite.Factory : null])!).WaitAsync(cancellationToken)).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _context?.Unload();
        if (File.Exists(Database))
        {
            RealSqlite.ReleaseFiles();
        }

        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private async Task<T> WithSettingAsync<T>(string name, Func<Task<T>> work)
    {
        string? before = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, "sqlite:" + Database);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, before);
        }
    }

    private sealed class Isolated(string[] own) : AssemblyLoadContext("web tests", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) =>
            own.FirstOrDefault(path => Path.GetFileNameWithoutExtension(path) == assemblyName.Name) is { } found ? LoadFromAssemblyPath(found) : null;
    }
}
