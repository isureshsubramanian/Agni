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

namespace Agni.Web.Tests.Accounts;

internal sealed class AccountsKit : IAsyncDisposable
{
    public const string Toml = "name = \"club\"\n\n[web]\n\n[database]\nkind = \"sqlite\"\nchanges = true\n";

    public const string Key = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

    public static readonly string[] Tables =
    [
        "create table notes (id integer primary key, person_id integer not null, text text not null)",
        "create table outbox (id integer primary key, kind text not null, to_address text not null, subject text not null, body text not null)",
        "create table agni_changes (at_ms bigint not null, command text not null, rows_changed bigint not null, changed_by text not null)",
    ];

    private static readonly SemaphoreSlim s_settings = new(1);

    private AssemblyLoadContext? _context;
    private TaskCompletionSource? _stop;
    private Task? _serving;
    private bool _holdsSettings;

    private AccountsKit(string folder) => Folder = folder;

    public string Folder { get; }

    public string Database => Path.Combine(Folder, "club.db");

    public string Main => Path.Combine(Folder, "main.agni");

    public string Said { get; private set; } = string.Empty;

    public MemoryStream Log { get; } = new();

    public string LogText => System.Text.Encoding.UTF8.GetString(Log.ToArray());

    public Uri Address { get; private set; } = new("about:blank");

    public static TargetProfile Web => TargetProfiles.Default.WithWeb();

    public static string Root => ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder of this machine was not found.");

    public static string Sample(string name)
    {
        using Stream stream = typeof(AccountsKit).Assembly.GetManifestResourceStream("F53-accounts/" + name + ".agni")
            ?? throw new CheckFailedException("The sample " + name + ".agni is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string Changed(string text, params (string Old, string New)[] changes)
    {
        foreach ((string old, string replacement) in changes)
        {
            if (!text.Contains(old, StringComparison.Ordinal))
            {
                throw new CheckFailedException("The sample does not hold the text to change: " + old);
            }

            text = text.Replace(old, replacement, StringComparison.Ordinal);
        }

        return text;
    }

    public static async Task<AccountsKit> OpenAsync(string name, string source, bool tables, CancellationToken cancellationToken, string toml = Toml, params (string Name, string Source)[] modules)
    {
        string root = FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!;
        var kit = new AccountsKit(Directory.CreateDirectory(Path.Combine(root, "artifacts", "web-accounts-tests", name + "-" + Guid.NewGuid().ToString("N"))).FullName);
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "agni.toml"), toml, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(kit.Main, source, cancellationToken).ConfigureAwait(false);
        foreach ((string part, string file, string text) in new[] { ("members", "list.txt", "members only"), ("plans", "plan.txt", "staff only") })
        {
            Directory.CreateDirectory(Path.Combine(kit.Folder, part));
            await File.WriteAllTextAsync(Path.Combine(kit.Folder, part, file), text, cancellationToken).ConfigureAwait(false);
        }

        foreach ((string module, string text) in modules)
        {
            await File.WriteAllTextAsync(Path.Combine(kit.Folder, module), text, cancellationToken).ConfigureAwait(false);
        }

        string[] login = tables ? [AccessTables.Script(AccessDatabase.Sqlite)] : [];
        await RealSqlite.RunAsync(kit.Database, cancellationToken, [.. Tables, .. login]).ConfigureAwait(false);
        return kit;
    }

    public async Task<string> DescribeAsync(CancellationToken cancellationToken)
    {
        DatabaseDriver.Use("sqlite", RealSqlite.Factory);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        await s_settings.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? before = Environment.GetEnvironmentVariable("DATABASE_URL");
        try
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", "sqlite:" + Database);
            int code = await AgniCommandLine.RunAsync(["database", "check", Main], output, error, cancellationToken).ConfigureAwait(false);
            return code == 0 ? string.Empty : output.ToString() + error;
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", before);
            s_settings.Release();
        }
    }

    public async Task<IReadOnlyList<Diagnostic>> CheckAsync(CancellationToken cancellationToken)
    {
        Agni.Semantics.CheckedProgram program = await LoadAsync(cancellationToken).ConfigureAwait(false);
        return [.. program.AllDiagnostics];
    }

    public async Task<string> CompileAsync(CancellationToken cancellationToken)
    {
        Agni.Semantics.CheckedProgram program = await LoadAsync(cancellationToken).ConfigureAwait(false);
        CompileResult result = await AgniCompiler.CompileAsync(program, Path.Combine(Folder, "bin"), Web,
            new CompileOptions { RuntimeLibraryPath = typeof(CheckedInt).Assembly.Location }, Root, allowLibrary: false, cancellationToken).ConfigureAwait(false);
        Check.True(result.Succeeded, DiagnosticText.Format([.. result.Diagnostics]) + string.Join("\n", result.Problems));
        return result.Files!.ProgramPath;
    }

    public async Task<(int Code, string Output, string Error)> ToolAsync(CancellationToken cancellationToken, params string[] arguments)
    {
        DatabaseDriver.Use("sqlite", RealSqlite.Factory);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        await s_settings.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? before = Environment.GetEnvironmentVariable("DATABASE_URL");
        try
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", "sqlite:" + Database);
            int code = await AgniCommandLine.RunAsync(["web", .. arguments], output, error, cancellationToken).ConfigureAwait(false);
            return (code, output.ToString(), error.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", before);
            s_settings.Release();
        }
    }

    public async Task<string?> ServeAsync(string programPath, CancellationToken cancellationToken, string key = Key)
    {
        _context ??= new Isolated(typeof(AgniDatabase).Assembly.Location, typeof(WebSite).Assembly.Location, typeof(AccountsKit).Assembly.Location);
        Assembly test = _context.LoadFromAssemblyName(typeof(AccountsKit).Assembly.GetName());
        using var image = new MemoryStream(await File.ReadAllBytesAsync(programPath, cancellationToken).ConfigureAwait(false));
        Assembly program = Directory.Exists(Path.ChangeExtension(programPath, WebStaticTable.FolderEnd)) ? _context.LoadFromAssemblyPath(programPath) : _context.LoadFromStream(image);
        MethodInfo run = test.GetType(typeof(AccountsDriver).FullName!, throwOnError: true)!.GetMethod(nameof(AccountsDriver.ServeAsync))!;
        string listen = Routes.ServedSite.FreeAddress();
        _stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var said = new StringWriter(CultureInfo.InvariantCulture);
        await s_settings.WaitAsync(cancellationToken).ConfigureAwait(false);
        _holdsSettings = true;
        Environment.SetEnvironmentVariable(AccountSiteNames.Key, key);
        Environment.SetEnvironmentVariable("DATABASE_URL", "sqlite:" + Database);
        _serving = (Task)run.Invoke(null, [program, RealSqlite.Factory, listen, said, Log, _stop.Task])!;
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waiting.CancelAfter(TimeSpan.FromSeconds(60));
        while (!said.ToString().Contains("Listening on ", StringComparison.Ordinal))
        {
            if (_serving.IsCompleted)
            {
                Release();
                try
                {
                    await _serving.ConfigureAwait(false);
                    return "ended";
                }
                catch (Exception problem)
                {
                    return (problem.InnerException ?? problem).Message;
                }
            }

            await Task.Delay(20, waiting.Token).ConfigureAwait(false);
        }

        Release();
        Said = said.ToString();
        string[] hostAndPort = listen.Split(':');
        Address = new UriBuilder("http", hostAndPort[0], int.Parse(hostAndPort[1], CultureInfo.InvariantCulture)).Uri;
        return null;
    }

    public async Task StopAsync()
    {
        _stop?.TrySetResult();
        if (_serving is not null)
        {
            try
            {
                await _serving.WaitAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
            }
            catch (Exception problem) when (problem is not OutOfMemoryException)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);

        Release();
        _context?.Unload();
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

    private void Release()
    {
        if (_holdsSettings)
        {
            _holdsSettings = false;
            Environment.SetEnvironmentVariable(AccountSiteNames.Key, null);
            Environment.SetEnvironmentVariable("DATABASE_URL", null);
            s_settings.Release();
        }
    }

    private async Task<Agni.Semantics.CheckedProgram> LoadAsync(CancellationToken cancellationToken)
    {
        string saved = Path.Combine(Folder, DatabaseDescription.FileName);
        DatabaseDescription? description = File.Exists(saved)
            ? DatabaseDescription.Read(await File.ReadAllTextAsync(saved, cancellationToken).ConfigureAwait(false)).Description
            : null;
        string source = await File.ReadAllTextAsync(Main, cancellationToken).ConfigureAwait(false);
        string toml = await File.ReadAllTextAsync(Path.Combine(Folder, "agni.toml"), cancellationToken).ConfigureAwait(false);
        string? calls = toml.Split('\n').FirstOrDefault(static line => line.StartsWith("calls = ", StringComparison.Ordinal))?.Split('"')[1];
        TargetProfile profile = !toml.Contains("[web]", StringComparison.Ordinal) ? TargetProfiles.Default : calls is null ? Web : TargetProfiles.Default.WithWeb([calls]);
        return await AgniCompiler.LoadProgramAsync(new SourceFile(Main, source), profile, Root, cancellationToken,
            databaseSettings: new DatabaseSettings(DatabaseEngine.Sqlite, Changes: true, description)).ConfigureAwait(false);
    }

    private sealed class Isolated(string runtime, string web, string tests) : AssemblyLoadContext("accounts", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) =>
            assemblyName.Name == Path.GetFileNameWithoutExtension(runtime) ? LoadFromAssemblyPath(runtime)
            : assemblyName.Name == Path.GetFileNameWithoutExtension(web) ? LoadFromAssemblyPath(web)
            : assemblyName.Name == Path.GetFileNameWithoutExtension(tests) ? LoadFromAssemblyPath(tests)
            : null;
    }
}
