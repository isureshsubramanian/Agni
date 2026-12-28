using System.Reflection;
using System.Runtime.Loader;
using Agni.Core;
using Agni.Sql.Checks;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Sql;
using Agni.Sqlite;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.DatabaseGroup;
using Agni.Tests.Functions;

namespace Agni.Tests.Database;

internal sealed class DatabaseCallKit : IDisposable
{
    public const string Types = """
        type Price = Int where value >= 0
        type SalePrice = Price where value <= 100

        record Item {
            id: Int
            name: Text
            price: SalePrice
            weight: Float?
            sold: Bool
            limit: Price?
        }

        record Added {
            id: Int
            name: Text
        }

        record NewItem {
            name: Text
            price: SalePrice?
        }

        """;

    public const string Programs = "use package \"Agni.Sql\"\nuse package \"Agni.Postgres\"\n\n" + Types;

    public static LibrarySettings Settings { get; } = SettingsFor(DatabaseEngine.Postgres);

    public static LibrarySettings SettingsFor(DatabaseEngine engine, bool changes = true) =>
        new(HandleLibrary.SqlPackage, new Dictionary<string, string> { ["kind"] = DatabaseDescription.KindName(engine), ["changes"] = changes ? "true" : "false" }, null) { IsDescribing = true };

    public static LibrarySettings SavedFor(DatabaseDescription description) =>
        SettingsFor(description.Engine) with
        {
            Saved = (description with
            {
                Commands = [.. description.Commands.Select(command =>
                    command with { Sent = SqlCommands.Check(command.Written, command.Use, description.Engine).Command!.Sent })],
            }).ToText(),
            IsDescribing = false,
        };

    private readonly WriterKit _writer;
    private readonly AssemblyLoadContext _context = new("database calls", isCollectible: true);

    private DatabaseCallKit(WriterKit writer, string programPath, PretendDatabase? pretend, string? provider)
    {
        _writer = writer;
        ProgramPath = programPath;
        if (provider is not null)
        {
            string runtime = Path.Combine(writer.Folder, "Agni.Runtime.dll");
            string database = Path.Combine(writer.Folder, "Agni.Sql.dll");
            File.Copy(typeof(LibraryHandle).Assembly.Location, runtime);
            File.Copy(typeof(DatabaseDriver).Assembly.Location, database);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "libraries", provider + ".dll"), Path.Combine(writer.Folder, provider + ".dll"));
            _context.LoadFromAssemblyPath(runtime);
            if (pretend is not null)
            {
                Type driver = _context.LoadFromAssemblyPath(database).GetType(typeof(DatabaseDriver).FullName!, throwOnError: true)!;
                driver.GetMethod(nameof(DatabaseDriver.Use))!.Invoke(null, ["postgresql", pretend]);
            }
        }

        using var image = new MemoryStream(File.ReadAllBytes(programPath));
        Program = _context.LoadFromStream(image);
    }

    public string ProgramPath { get; }

    public Assembly Program { get; }

    public static CoreProgram Lower(string source, LibrarySettings? settings = null)
    {
        CheckedFile file = Checker.Check(Parser.Parse(new SourceFile("shop.agni", source.StartsWith("use package", StringComparison.Ordinal) ? source : Programs + source)), null, settings ?? Settings);
        Check.True(!file.HasErrors, "the program checks without errors:\n" + DiagnosticText.Format(file.AllDiagnostics));
        return CoreLowering.Lower(file);
    }

    public static async Task<DatabaseCallKit> CompileAsync(string name, CoreProgram program, CancellationToken cancellationToken, PretendDatabase? pretend = null, string? provider = null)
    {
        WriterKit writer = await WriterKit.OpenAsync(name, cancellationToken).ConfigureAwait(false);
        Outcome<ProgramWriter> made = CodeGenerator.Generate(program, writer.Catalog, TargetProfiles.Default, name, allowLibrary: true);
        Check.True(made.Succeeded, "the program is written: " + string.Join(" ", made.Problems));
        ProgramFiles files = await made.Value.SaveAsync(writer.Folder, cancellationToken).ConfigureAwait(false);
        return new DatabaseCallKit(writer, files.ProgramPath, pretend, provider);
    }

    public static async Task<DatabaseCallKit> ConnectAsync(string name, CoreProgram program, PretendDatabase pretend, CancellationToken cancellationToken)
    {
        CoreProgram described = program with { Database = Settings with { Saved = new DatabaseDescription(DatabaseEngine.Postgres, true, []).ToText() } };
        DatabaseCallKit kit = await CompileAsync(name, described, cancellationToken, pretend, "Agni.Postgres").ConfigureAwait(false);
        string? previous = Environment.GetEnvironmentVariable("DATABASE_URL");
        try
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", "postgresql://agni_test:test@localhost/agni_calls_test");
            object? found = await kit.CallAsync("connect_now").ConfigureAwait(false);
            Check.Equal("connected", (string?)await kit.CallAsync("show_connected", found).ConfigureAwait(false), "the pretend database is open");
            return kit;
        }
        catch
        {
            kit.Dispose();
            throw;
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", previous);
        }
    }

    public static CoreProgram Answering(CoreProgram program) =>
        program with { Functions = [.. program.Functions.Select(static f => AskedAt(f) < 0 || f.Parameters.Count == 0 ? f : Answering(f))] };

    public static CoreProgram GivingValues(CoreProgram program) =>
        program with { Functions = [.. program.Functions.Select(static f => AskedAt(f) is >= 0 and var at && CallAt(f, at) is { Values: { } values }
            ? f with { ReturnType = CoreType.LibraryValues, IsAsync = false, Body = [.. f.Body.Take(at), new CoreJump(CoreJumpKind.Return, null, values, f.Span)] }
            : f)] };

    public async Task<object?> CallAsync(string function, params object?[] arguments)
    {
        MethodInfo method = Program.GetTypes().SelectMany(static t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Single(m => m.Name == function);
        object? answer = method.Invoke(null, BindingFlags.DoNotWrapExceptions, null, arguments, null);
        if (answer is not Task waiting)
        {
            return answer;
        }

        await waiting.ConfigureAwait(false);
        return waiting.GetType().GetProperty("Result")!.GetValue(waiting);
    }

    public void Dispose()
    {
        _context.Unload();
        try
        {
            _writer.Dispose();
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
            _writer.Catalog.Dispose();
        }
    }

    private static int AskedAt(CoreFunction function) =>
        function.Body.ToList().FindIndex(static s => s is CoreSet { Value: CoreAwait { Call: CoreHandleCall } });

    private static CoreHandleCall CallAt(CoreFunction function, int at) => (CoreHandleCall)((CoreAwait)((CoreSet)function.Body[at]).Value).Call;

    private static CoreFunction Answering(CoreFunction function)
    {
        int at = AskedAt(function);
        var step = (CoreSet)function.Body[at];
        CoreLocal answer = function.Locals[0] with { Type = step.Value.Type };
        return function with
        {
            Parameters = [answer, .. function.Parameters.Skip(1)],
            Locals = [answer, .. function.Locals.Skip(1)],
            Body = [.. function.Body.Take(at), step with { Value = new CoreRead(answer, step.Span) }, .. function.Body.Skip(at + 1)],
        };
    }
}
