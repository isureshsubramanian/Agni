using System.Reflection;
using System.Runtime.Loader;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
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

        record NewItem {
            name: Text
            price: SalePrice?
        }

        """;

    public const string Asked = """

        fn ask_for_user(db: Database, name: Text) -> Database {
            return db
        }

        fn ask_with_limit(db: Database, seconds: Int) -> Database {
            return db
        }

        async fn ask_open() -> Result<Database, DbError> {
            return await ask_open()
        }

        async fn ask_read(db: Database, word: Text, most: Int) -> Result<List<Item>, DbError> {
            return await ask_read(db, word, most)
        }

        async fn ask_change_read(db: Database, word: Text, most: Int) -> Result<List<Item>, DbError> {
            return await ask_change_read(db, word, most)
        }

        async fn ask_read_one(db: Database, id: Int) -> Result<Item?, DbError> {
            return await ask_read_one(db, id)
        }

        async fn ask_change(db: Database, a: Int, b: Float, c: Bool, d: Text, e: Price?, f: Text?, g: List<Int>, h: List<Text>, most: Int) -> Result<Int, DbError> {
            return await ask_change(db, a, b, c, d, e, f, g, h, most)
        }

        async fn ask_change_many(db: Database, items: List<NewItem>, most: Int) -> Result<Int, DbError> {
            return await ask_change_many(db, items, most)
        }

        """;

    private static readonly SqlCommandText Select = new("select \"x\" where name = $1", "select \"x\" where name = @p1", 1, "select");

    private static readonly SqlCommandText Insert = new("insert into item (name, price) values ($1, $2)", "insert into item (name, price) values (@p1, @p2)", 2, "insert")
    {
        InsertTable = "item",
        InsertColumns = ["name", "price"],
    };

    private static readonly Dictionary<string, (DatabaseCallKind Kind, SqlCommandText? Command)> Calls = new(StringComparer.Ordinal)
    {
        ["ask_for_user"] = (DatabaseCallKind.ForUser, null),
        ["ask_with_limit"] = (DatabaseCallKind.WithLimit, null),
        ["ask_open"] = (DatabaseCallKind.Open, null),
        ["ask_read"] = (DatabaseCallKind.Read, Select),
        ["ask_change_read"] = (DatabaseCallKind.ChangeRead, Insert),
        ["ask_read_one"] = (DatabaseCallKind.ReadOne, Select),
        ["ask_change"] = (DatabaseCallKind.Change, Insert),
        ["ask_change_many"] = (DatabaseCallKind.ChangeMany, Insert),
    };

    private readonly WriterKit _writer;
    private readonly AssemblyLoadContext _context = new("database calls", isCollectible: true);

    private DatabaseCallKit(WriterKit writer, string programPath)
    {
        _writer = writer;
        ProgramPath = programPath;
        Program = _context.LoadFromAssemblyPath(programPath);
    }

    public string ProgramPath { get; }

    public Assembly Program { get; }

    public static CoreProgram Lower(string source)
    {
        CheckedFile file = Checker.Check(Parser.Parse(new SourceFile("shop.agni", Types + source + Asked)));
        Check.True(!file.HasErrors, "the program checks without errors:\n" + DiagnosticText.Format(file.AllDiagnostics));
        Mark(file);
        return CoreLowering.Lower(file);
    }

    public static void Mark(CheckedFile file)
    {
        var found = new Dictionary<SyntaxNode, DatabaseCall>(ReferenceEqualityComparer.Instance);
        foreach (SyntaxNode node in file.Tree.Root.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.CallExpression))
        {
            if (file.SymbolOf(node) is FunctionSymbol function && Calls.TryGetValue(function.Name, out (DatabaseCallKind Kind, SqlCommandText? Command) call))
            {
                SyntaxNode[] given = [.. new CallSyntax(node).Arguments.Select(static a => a.Value)];
                bool limited = call.Kind is DatabaseCallKind.Read or DatabaseCallKind.Change or DatabaseCallKind.ChangeRead or DatabaseCallKind.ChangeMany;
                AgniType? row = call.Kind switch
                {
                    DatabaseCallKind.Read or DatabaseCallKind.ChangeRead or DatabaseCallKind.ReadOne => function.ReturnType.Element!.Element,
                    DatabaseCallKind.ChangeMany => function.Parameters[1].Type.Element,
                    _ => null,
                };
                found.Add(node, new DatabaseCall(call.Kind, call.Command, given.FirstOrDefault(), given.Length == 0 ? [] : given[1..(limited ? ^1 : ^0)], limited ? given[^1] : null, row));
            }
        }

        typeof(CheckedFile).GetProperty(nameof(CheckedFile.DatabaseCalls))!.SetValue(file, found);
        typeof(CheckedFile).GetProperty(nameof(CheckedFile.DatabaseSettings))!.SetValue(file, new DatabaseSettings(DatabaseEngine.Postgres, true, null));
    }

    public static async Task<DatabaseCallKit> CompileAsync(string name, CoreProgram program, CancellationToken cancellationToken)
    {
        WriterKit writer = await WriterKit.OpenAsync(name, cancellationToken).ConfigureAwait(false);
        Outcome<ProgramWriter> made = CodeGenerator.Generate(program, writer.Catalog, TargetProfiles.Default, name, allowLibrary: true);
        Check.True(made.Succeeded, "the program is written: " + string.Join(" ", made.Problems));
        ProgramFiles files = await made.Value.SaveAsync(writer.Folder, cancellationToken).ConfigureAwait(false);
        return new DatabaseCallKit(writer, files.ProgramPath);
    }

    public static CoreProgram Answering(CoreProgram program) =>
        program with { Functions = [.. program.Functions.Select(static f => AskedAt(f) < 0 || f.Parameters.Count == 0 ? f : Answering(f))] };

    public static CoreProgram GivingValues(CoreProgram program) =>
        program with { Functions = [.. program.Functions.Select(static f => AskedAt(f) is >= 0 and var at && CallAt(f, at) is { Values: { } values }
            ? f with { ReturnType = CoreType.DatabaseValues, IsAsync = false, Body = [.. f.Body.Take(at), new CoreJump(CoreJumpKind.Return, null, values, f.Span)] }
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
        _writer.Dispose();
    }

    private static int AskedAt(CoreFunction function) =>
        function.Body.ToList().FindIndex(static s => s is CoreSet { Value: CoreAwait { Call: CoreDatabaseCall } });

    private static CoreDatabaseCall CallAt(CoreFunction function, int at) => (CoreDatabaseCall)((CoreAwait)((CoreSet)function.Body[at]).Value).Call;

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
