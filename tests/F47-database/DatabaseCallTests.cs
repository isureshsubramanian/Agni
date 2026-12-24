using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.Database;

internal static class DatabaseCallTests
{
    private const string Program = """
        async fn connect(db: Database) -> Result<Database, DbError> {
            return await ask_open()
        }

        async fn find(db: Database, word: Text) -> Result<List<Item>, DbError> {
            return await ask_read(db, word, 100)
        }

        async fn add(db: Database, word: Text) -> Result<List<Item>, DbError> {
            let items = await ask_change_read(db, word, 5)?
            return Ok(items)
        }

        async fn one(db: Database, id: Int) -> Result<Item?, DbError> {
            return await ask_read_one(db, id)
        }

        async fn change(db: Database, a: Int, e: Price?, f: Text?, g: List<Int>, most: Int) -> Result<Int, DbError> {
            return await ask_change(db, a, 2.5, true, "ann", e, f, g, ["x", "y"], most)
        }

        async fn change_none(db: Database) -> Result<Int, DbError> {
            return await ask_change(db, 1, 2.5, false, "", None, None, [], [], 9)
        }

        async fn load(db: Database, items: List<NewItem>) -> Result<Int, DbError> {
            return await ask_change_many(db, items, 1000)
        }

        async fn load_two(db: Database) -> Result<Int, DbError> {
            return await load(db, [NewItem(name: "a", price: Some(5)), NewItem(name: "b", price: None)])
        }

        fn chosen(db: Database) -> Database {
            return ask_with_limit(ask_for_user(db, "ann"), 120)
        }

        fn show_items(found: Result<List<Item>, DbError>) -> Text {
            return "{found}"
        }

        fn show_one(found: Result<Item?, DbError>) -> Text {
            return "{found}"
        }

        fn show_count(found: Result<Int, DbError>) -> Text {
            return match found {
                Ok(n) => "changed {n}"
                Err(problem) => "{problem.kind}: {problem}"
            }
        }

        fn show_connected(found: Result<Database, DbError>) -> Text {
            return match found {
                Ok(_) => "connected"
                Err(problem) => "no connection: {problem}"
            }
        }

        """;

    private static readonly object?[] Good = [1L, "pen", 100L, 1.5, true, 7L];

    [Test]
    private static async Task Answers_become_records_options_and_errors(CancellationToken cancellationToken)
    {
        CoreProgram program = DatabaseCallKit.Answering(DatabaseCallKit.Lower(Program));
        using DatabaseCallKit kit = await DatabaseCallKit.CompileAsync("f47answers", program, cancellationToken).ConfigureAwait(false);
        const string Pen = "Item(id: 1, name: \"pen\", price: 100, weight: Some(1.5), sold: true, limit: Some(7))";
        (string Label, string Function, string Show, DatabaseAnswer Answer, object?[] More, string Expected)[] rows =
        [
            ("no rows", "find", "show_items", Rows(), ["w"], "Ok([])"),
            ("one row", "find", "show_items", Rows(Good), ["w"], "Ok([" + Pen + "])"),
            ("missing values", "find", "show_items", Rows(Good, [2L, "", 0L, null, false, null]), ["w"],
                "Ok([" + Pen + ", Item(id: 2, name: \"\", price: 0, weight: None, sold: false, limit: None)])"),
            ("a value above the inner rule", "find", "show_items", Rows(Good, [2L, "x", 101L, null, false, null]), ["w"],
                "Err(row 2, column price: the value does not fit SalePrice where value <= 100)"),
            ("a value below the outer rule", "find", "show_items", Rows([2L, "x", -98765L, null, false, null], Good), ["w"],
                "Err(row 1, column price: the value does not fit Price where value >= 0)"),
            ("a rule on an optional field", "add", "show_items", Rows(Good, Good, [3L, "x", 1L, null, false, -98765L]), ["w"],
                "Err(row 3, column limit: the value does not fit Price where value >= 0)"),
            ("a failure while reading", "find", "show_items", Failed("TooManyRows", "there are more than 100 rows"), ["w"], "Err(there are more than 100 rows)"),
            ("a failure passed on by ?", "add", "show_items", Failed("Blocked", "try later"), ["w"], "Err(try later)"),
            ("no single row", "one", "show_one", Rows(), [1L], "Ok(None)"),
            ("a single row", "one", "show_one", Rows(Good), [1L], "Ok(Some(" + Pen + "))"),
            ("a single bad row", "one", "show_one", Rows([1L, "x", 101L, null, false, null]), [1L],
                "Err(row 1, column price: the value does not fit SalePrice where value <= 100)"),
            ("too many for one", "one", "show_one", Failed("TooManyRows", "more than one row fits"), [1L], "Err(more than one row fits)"),
            ("a number of changes", "change_none", "show_count", new DatabaseAnswer { Changed = 3 }, [], "changed 3"),
            ("a refused change", "change_none", "show_count", Failed("Refused", "the database said no"), [], "Refused: the database said no"),
        ];
        await RunAsync(rows.Select(row => (row.Label, (Func<Task>)(async () =>
        {
            object? found = await kit.CallAsync(row.Function, [row.Answer, .. row.More]).ConfigureAwait(false);
            Check.Equal(row.Expected, (string?)await kit.CallAsync(row.Show, found).ConfigureAwait(false), "the result as text");
        }))), cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Values_are_handed_over_in_order(CancellationToken cancellationToken)
    {
        CoreProgram program = DatabaseCallKit.GivingValues(DatabaseCallKit.Lower(Program));
        Check.Contains(" 1000)", CorePrinter.Print(DatabaseCallKit.Lower(Program).FindFunction("load")!));
        using DatabaseCallKit kit = await DatabaseCallKit.CompileAsync("f47values", program, cancellationToken).ConfigureAwait(false);
        var some = new AgniSome<long>(4);
        AgniList<long> numbers = new AgniList<long>(2).Add(7).Add(8);
        (string Label, string Function, object?[] More, string Expected)[] rows =
        [
            ("a text", "find", ["it's"], "row it's"),
            ("every kind", "change", [1L, some, new AgniSome<string>("t"), numbers, 9L], "row 1|2.5|True|ann|4|t|[7,8]|[x,y]"),
            ("missing values", "change", [1L, new AgniNone<long>(), new AgniNone<string>(), new AgniList<long>(0), 9L], "row 1|2.5|True|ann|none|none|[]|[x,y]"),
            ("None written in the call", "change_none", [], "row 1|2.5|False||none|none|[]|[]"),
        ];
        await RunAsync(rows.Select(row => (row.Label, (Func<Task>)(async () =>
        {
            var values = (DatabaseValues)(await kit.CallAsync(row.Function, [null, .. row.More]).ConfigureAwait(false))!;
            Check.Equal(row.Expected, "row " + Shown(values.Row), "the values");
        }))), cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Change_many_hands_over_one_row_per_record(CancellationToken cancellationToken)
    {
        const string Source = """
            async fn load(db: Database, first: Text, times: Int) -> Result<Int, DbError> {
                var items: List<NewItem> = []
                for i in 0..times {
                    mut items.push(NewItem(name: first, price: if i == 0 { Some(5) } else { None }))
                }

                return await ask_change_many(db, items, 1000)
            }
            """;
        using DatabaseCallKit kit = await DatabaseCallKit.CompileAsync("f47rows", DatabaseCallKit.GivingValues(DatabaseCallKit.Lower(Source)), cancellationToken).ConfigureAwait(false);
        foreach ((long times, string expected) in new[] { (0L, ""), (1L, "a|5"), (3L, "a|5;a|none;a|none") })
        {
            var values = (DatabaseValues)(await kit.CallAsync("load", null, "a", times).ConfigureAwait(false))!;
            Check.Equal(expected, string.Join(';', values.Rows.Select(Shown)), "the rows of " + times);
            Check.Equal(0, values.Row.Count, "nothing is left over");
        }
    }

    [Test]
    private static async Task Every_database_step_is_written_as_working_code(CancellationToken cancellationToken)
    {
        CoreProgram program = DatabaseCallKit.Lower(Program);
        program = program with { Functions = [.. program.Functions, .. new[] { CoreDatabaseAction.Begin, CoreDatabaseAction.Save, CoreDatabaseAction.Undo }.Select(Step)] };
        using DatabaseCallKit kit = await DatabaseCallKit.CompileAsync("f47steps", program, cancellationToken).ConfigureAwait(false);
        foreach (MethodInfo method in kit.Program.GetTypes().Where(static t => !t.ContainsGenericParameters)
            .SelectMany(static t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(static m => !m.ContainsGenericParameters))
        {
            RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }

        using var pe = new PEReader(File.OpenRead(kit.ProgramPath));
        MetadataReader reader = pe.GetMetadataReader();
        string[] called = [.. reader.MemberReferences.Select(reader.GetMemberReference)
            .Where(m => m.Parent.Kind == HandleKind.TypeReference && reader.GetString(reader.GetTypeReference((TypeReferenceHandle)m.Parent).Name) == nameof(AgniDatabase))
            .Select(m => reader.GetString(m.Name)).Distinct().Order(StringComparer.Ordinal)];
        Check.Equal("Begin Change ChangeMany ChangeRead ForUser Open Read Save Undo WithLimit", string.Join(' ', called), "the runtime methods in use");
        var texts = new HashSet<string>(StringComparer.Ordinal);
        for (UserStringHandle handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = reader.GetNextHandle(handle))
        {
            texts.Add(reader.GetUserString(handle));
        }

        foreach (string expected in new[] { "postgresql", "select \"x\" where name = $1", "select \"x\" where name = @p1", "insert", "item", "id:Int", "price:Int", "weight:Float?", "limit:Int?", "sold:Bool" })
        {
            Check.True(texts.Contains(expected), "the program carries the text " + expected);
        }
    }

    [Test]
    private static async Task Modules_keep_their_database_calls(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("f47modules");
        try
        {
            string entry = Path.Combine(folder, "app.agni");
            await File.WriteAllTextAsync(entry, "use shop\n\nfn main() {\n    print(\"hi\")\n}\n", cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(folder, "shop.agni"), DatabaseCallKit.Types + Program + DatabaseCallKit.Asked, cancellationToken).ConfigureAwait(false);
            Agni.Semantics.CheckedProgram modules = await ProgramLoader.LoadAsync(entry, cancellationToken).ConfigureAwait(false);
            Check.True(!modules.HasErrors, DiagnosticText.Format(modules.AllDiagnostics));
            DatabaseCallKit.Mark(modules.Files["shop"]);
            CoreProgram program = CoreLowering.Lower(modules);
            Check.Equal(DatabaseEngine.Postgres, program.Database!.Engine, "the settings reach the program");
            using DatabaseCallKit kit = await DatabaseCallKit.CompileAsync("app", DatabaseCallKit.Answering(program), cancellationToken).ConfigureAwait(false);
            object? found = await kit.CallAsync("find", Rows([1L, "x", 101L, null, false, null]), "w").ConfigureAwait(false);
            Check.Equal("Err(row 1, column price: the value does not fit SalePrice where value <= 100)", (string?)await kit.CallAsync("show_items", found).ConfigureAwait(false), "a rule of another module");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task The_interpreter_refuses_and_the_core_form_can_be_read(CancellationToken cancellationToken)
    {
        CoreProgram program = DatabaseCallKit.Lower(Program + "async fn main() {\n    print(\"before\")\n    let found = await ask_open()\n    print(\"after\")\n}\n");
        using var output = new StringWriter { NewLine = "\n" };
        CoreRunResult run = await CoreInterpreter.RunMainAsync(program, output, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.DatabaseCall, run.Outcome, "the outcome");
        Check.Equal(CoreDatabaseNames.NotInterpreted, run.StopMessage, "the message");
        Check.Equal("before\n", output.ToString(), "what was printed");
        (string Function, string Part)[] rows =
        [
            ("connect", "(await (database-call Open))"),
            ("find", "(await (database-call Read \"select \\\"x\\\" where name = $1\" [id:Int, name:Text, price:Int, weight:Float?, sold:Bool, limit:Int?] db $t1 100))"),
            ("one", "$t1 1))"),
            ("chosen", "(database WithLimit $t1 120)"),
            ("chosen", "(database ForUser db \"ann\")"),
        ];
        foreach ((string function, string part) in rows)
        {
            Check.Contains(part, CoreKit.Printed(program, function));
        }
    }

    private static CoreFunction Step(CoreDatabaseAction action)
    {
        TextSpan at = default;
        var database = new CoreLocal(0, "db", CoreType.Database, CoreLocalKind.Parameter, at);
        CoreType type = action == CoreDatabaseAction.Begin ? CoreType.DatabaseOpening : CoreType.DatabaseAnswer;
        var answer = new CoreLocal(1, "answer", type, CoreLocalKind.Let, at);
        return new CoreFunction("step_" + action, CoreFunctionKind.Function, false, [database], type, [database, answer],
        [
            new CoreSet(answer, new CoreAwait(new CoreDatabaseCall(action, null, new CoreRead(database, at), null, null, type, at), at), at),
            new CoreJump(CoreJumpKind.Return, null, new CoreRead(answer, at), at),
        ], at, at)
        { IsAsync = true };
    }

    private static DatabaseAnswer Rows(params object?[][] rows) => new() { Rows = rows };

    private static DatabaseAnswer Failed(string kind, string message) => new() { Failure = new DatabaseFailure(kind, message) };

    private static string Shown(IReadOnlyList<object?> row) => string.Join('|', row.Select(static value => value switch
    {
        null => "none",
        long[] numbers => "[" + string.Join(',', numbers) + "]",
        string[] texts => "[" + string.Join(',', texts) + "]",
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
    }));

    private static async Task RunAsync(IEnumerable<(string Label, Func<Task> Check)> rows, CancellationToken cancellationToken)
    {
        foreach ((string label, Func<Task> check) in rows)
        {
            await TestRows.RunAsync(label, _ => check(), cancellationToken).ConfigureAwait(false);
        }
    }
}
