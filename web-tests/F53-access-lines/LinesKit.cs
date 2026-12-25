using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Web.Tests.Lines;

internal sealed class LinesKit : IDisposable
{
    public const string Toml = "name = \"shop\"\n\n[web]\n\n[database]\nkind = \"sqlite\"\nchanges = true\n";

    public static readonly string[] Tables =
    [
        "create table orders (id integer primary key, customer_id integer not null, total integer not null, twice integer generated always as (total * 2) stored)",
        "create table order_line (id integer primary key, order_id integer not null references orders(id), item text not null)",
        "create table notes (id integer primary key, person_id integer not null, text text not null)",
        "create table item (id integer primary key, name text not null)",
        "create view order_view as select id, total from orders",
        "create table agni_changes (at_ms bigint not null, command text not null, rows_changed bigint not null, changed_by text not null)",
        "create trigger agni_changes_keep before delete on agni_changes begin select raise(abort, 'kept'); end",
        "create trigger agni_changes_same before update on agni_changes begin select raise(abort, 'kept'); end",
    ];

    private AssemblyLoadContext? _context;

    private LinesKit(string folder) => Folder = folder;

    public string Folder { get; }

    public string Database => Path.Combine(Folder, "shop.db");

    public string Main => Path.Combine(Folder, "main.agni");

    public static TargetProfile Web => TargetProfiles.Default.WithWeb();

    public static string Root => ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder of this machine was not found.");

    public static IReadOnlyDictionary<string, string> Parts(string sample, string name)
    {
        using Stream stream = typeof(LinesKit).Assembly.GetManifestResourceStream("F53-lines/" + sample + ".agni")
            ?? throw new CheckFailedException("The sample " + sample + ".agni is missing.");
        using var reader = new StreamReader(stream);
        string mark = new string('/', 2) + " === ";
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string part in reader.ReadToEnd().Split(mark).Where(static p => p.Length > 0))
        {
            int end = part.IndexOf('\n', StringComparison.Ordinal);
            string[] head = part[..end].Split(' ');
            if (head[0] == name)
            {
                files[head[1]] = part[(end + 1)..];
            }
        }

        return files.Count == 0 ? throw new CheckFailedException("The sample " + sample + ".agni has no part " + name + ".") : files;
    }

    public static IReadOnlyDictionary<string, string> Changed(IReadOnlyDictionary<string, string> files, params (string File, string Old, string New)[] changes)
    {
        var changed = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach ((string file, string old, string replacement) in changes)
        {
            string text = changed.GetValueOrDefault(file) ?? string.Empty;
            if (old.Length > 0 && !text.Contains(old, StringComparison.Ordinal))
            {
                throw new CheckFailedException(file + " does not hold the text to change: " + old);
            }

            changed[file] = old.Length == 0 ? text + replacement : text.Replace(old, replacement, StringComparison.Ordinal);
        }

        return changed;
    }

    public static string WithoutTables(string saved)
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse(saved)!.AsObject();
        json.Remove("tables");
        json.Remove("foreignKeys");
        return json.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static async Task<LinesKit> OpenAsync(string name, IReadOnlyDictionary<string, string> files, CancellationToken cancellationToken, params string[] rows)
    {
        string root = FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!;
        var kit = new LinesKit(Directory.CreateDirectory(Path.Combine(root, "artifacts", "web-lines-tests", name + "-" + Guid.NewGuid().ToString("N"))).FullName);
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "agni.toml"), Toml, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(files, cancellationToken).ConfigureAwait(false);
        await RealSqlite.RunAsync(kit.Database, cancellationToken, [.. Tables, .. rows]).ConfigureAwait(false);
        return kit;
    }

    public async Task WriteAsync(IReadOnlyDictionary<string, string> files, CancellationToken cancellationToken)
    {
        foreach ((string file, string text) in files)
        {
            await File.WriteAllTextAsync(Path.Combine(Folder, file), text, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<(int Code, string[] Errors, string Shown)> DatabaseCheckAsync(CancellationToken cancellationToken, string file = "main.agni")
    {
        DatabaseDriver.Use("sqlite", RealSqlite.Factory);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        string? before = Environment.GetEnvironmentVariable("DATABASE_URL");
        try
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", "sqlite:" + Database);
            int code = await AgniCommandLine.RunAsync(["database", "check", Path.Combine(Folder, file), "--json"], output, error, cancellationToken).ConfigureAwait(false);
            string text = output.ToString();
            string[] codes = [];
            if (text.TrimStart().StartsWith('{'))
            {
                using JsonDocument json = JsonDocument.Parse(text);
                codes = json.RootElement.TryGetProperty("diagnostics", out JsonElement found)
                    ? [.. found.EnumerateArray().Where(static d => d.GetProperty("severity").GetString() == "error").Select(static d => d.GetProperty("code").GetString()!)]
                    : [];
            }

            return (code, codes, text + error);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", before);
        }
    }

    public async Task<Agni.Semantics.CheckedProgram> LoadAsync(CancellationToken cancellationToken)
    {
        string saved = Path.Combine(Folder, DatabaseDescription.FileName);
        DatabaseDescription? description = File.Exists(saved)
            ? DatabaseDescription.Read(await File.ReadAllTextAsync(saved, cancellationToken).ConfigureAwait(false)).Description
            : null;
        string source = await File.ReadAllTextAsync(Main, cancellationToken).ConfigureAwait(false);
        return await AgniCompiler.LoadProgramAsync(new SourceFile(Main, source), Web, Root, cancellationToken,
            databaseSettings: new DatabaseSettings(DatabaseEngine.Sqlite, Changes: true, description)).ConfigureAwait(false);
    }

    public static string[] Errors(IEnumerable<Diagnostic> diagnostics) =>
        [.. diagnostics.Where(static d => d.Severity == Severity.Error).Select(static d => d.Code)];

    public static string Shown(IEnumerable<Diagnostic> diagnostics) => DiagnosticText.Format([.. diagnostics]);

    public async Task<string> CompileAsync(CancellationToken cancellationToken)
    {
        Agni.Semantics.CheckedProgram program = await LoadAsync(cancellationToken).ConfigureAwait(false);
        CompileResult result = await AgniCompiler.CompileAsync(program, Path.Combine(Folder, "bin"), Web,
            new CompileOptions { RuntimeLibraryPath = typeof(CheckedInt).Assembly.Location }, Root, allowLibrary: false, cancellationToken).ConfigureAwait(false);
        Check.True(result.Succeeded, Shown(result.Diagnostics) + string.Join("\n", result.Problems));
        return result.Files!.ProgramPath;
    }

    public async Task<string[]> AskAsync(string programPath, bool together, CancellationToken cancellationToken,
        params (string Function, long? Owner, string[] Roles, object?[] Inputs)[] asks)
    {
        if (_context is null)
        {
            _context = new Isolated(typeof(AgniDatabase).Assembly.Location, typeof(LinesKit).Assembly.Location);
        }

        Assembly test = _context.LoadFromAssemblyName(typeof(LinesKit).Assembly.GetName());
        using var image = new MemoryStream(await File.ReadAllBytesAsync(programPath, cancellationToken).ConfigureAwait(false));
        Assembly program = _context.LoadFromStream(image);
        MethodInfo run = test.GetType(typeof(LinesDriver).FullName!, throwOnError: true)!.GetMethod(nameof(LinesDriver.RunAsync))!;
        string? before = Environment.GetEnvironmentVariable("DATABASE_URL");
        Environment.SetEnvironmentVariable("DATABASE_URL", "sqlite:" + Database);
        try
        {
            var running = (Task<string[]>)run.Invoke(null, [program, RealSqlite.Factory, "{\"kind\":\"sqlite\",\"changeRecord\":true,\"commands\":[]}", asks, together])!;
            return await running.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", before);
        }
    }

    public void Dispose()
    {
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

    private sealed class Isolated(string runtime, string tests) : AssemblyLoadContext("owned lines", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) =>
            assemblyName.Name == Path.GetFileNameWithoutExtension(runtime) ? LoadFromAssemblyPath(runtime)
            : assemblyName.Name == Path.GetFileNameWithoutExtension(tests) ? LoadFromAssemblyPath(tests)
            : null;
    }
}
