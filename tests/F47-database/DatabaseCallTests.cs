using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Sql.Checks;
using Agni.TestRunner;
using Agni.Tests.DatabaseGroup;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.Database;

internal static class DatabaseCallTests
{
    private const string Program = """
        async fn connect(db: Database) -> Result<Database, DbError> {
            return await open_database()
        }

        async fn find(db: Database, word: Text) -> Result<List<Item>, DbError> {
            return await db.read(sql"select id, name, price, weight, sold, \"limit\" from item where name = $1", word, most: 100)
        }

        async fn add(db: Database, word: Text) -> Result<List<Added>, DbError> {
            let made: List<Added> = await db.change_read(sql"insert into item (name) values ($1) returning id, name", word, most: 5)?
            return Ok(made)
        }

        async fn one(db: Database, id: Int) -> Result<Item?, DbError> {
            return await db.read_one(sql"select id, name, price, weight, sold, \"limit\" from item where id = $1", id)
        }

        async fn change(db: Database, a: Int, e: Price?, f: Text?, g: List<Price>, most: Int) -> Result<Int, DbError> {
            return await db.change(sql"update item set price = $1, weight = $2, sold = $3, name = $4, \"limit\" = $5, note = $6 where id in ($7) and name in ($8)", a, 2.5, true, "ann", e, f, g, ["x", "y"], most: most)
        }

        async fn change_none(db: Database) -> Result<Int, DbError> {
            let no_price: Price? = None
            let no_note: Text? = None
            let ids: List<Int> = []
            let names: List<Text> = []
            return await db.change(sql"update item set price = $1, weight = $2, sold = $3, name = $4, \"limit\" = $5, note = $6 where id in ($7) and name in ($8)", 1, 2.5, false, "", no_price, no_note, ids, names, most: 9)
        }

        async fn load(db: Database, items: List<NewItem>) -> Result<Int, DbError> {
            return await db.change_many(sql"insert into item (name, price) values ($1, $2)", items, most: 1000)
        }

        async fn load_two(db: Database) -> Result<Int, DbError> {
            return await load(db, [NewItem(name: "a", price: Some(5)), NewItem(name: "b", price: None)])
        }

        async fn chosen(db: Database, word: Text) -> Result<List<Item>, DbError> {
            return await db.for_user("ann").with_limit(120).read(sql"select id, name, price, weight, sold, \"limit\" from item where name = $1", word, most: 100)
        }

        fn show_items(found: Result<List<Item>, DbError>) -> Text {
            return "{found}"
        }

        fn show_added(found: Result<List<Added>, DbError>) -> Text {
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

    private const string Drafts = """
        use package "Agni.Drafts"

        record Line { number: Int, line: Text }

        record Word { line: Text }

        record Wrong { number: Text }

        async fn work(d: drafts.Draft) -> Result<Nothing, drafts.DraftError> {
            match await d.with_room(1).add_many([Word(line: "a"), Word(line: "b")]) {
                Ok(_) => print("room")
                Err(e) => print("room for one: {e.kind}")
            }

            await drafts.together d {
                let added = await d.add_many([Word(line: "apple"), Word(line: "pear"), Word(line: "avocado")])?
                assert added == 3
            }?
            let some: List<Line> = await d.find(draft"starts with $1", "a", most: 5)?
            print("{some}")
            let few: Result<List<Line>, drafts.DraftError> = await d.lines(most: 2)
            match few {
                Ok(_) => print("all")
                Err(e) => print("{e.kind}")
            }

            let second: Line? = await d.line_at(2)?
            let ninth: Line? = await d.line_at(9)?
            print("{second} {ninth}")
            print("{some.length + 1} of {await d.count()?}, last {await d.last()?}")
            let wrong: Result<List<Wrong>, drafts.DraftError> = await d.lines(most: 5)
            match wrong {
                Ok(_) => print("read")
                Err(e) => print("{e.kind}")
            }

            return Ok()
        }

        async fn main() {
            match await drafts.open() {
                Ok(d) => {
                    match await work(d) {
                        Ok() => { }
                        Err(e) => print("failed: {e}")
                    }
                }
                Err(e) => print("closed: {e}")
            }
        }

        """;

    private const string Checked = """
        async fn connect_now() -> Result<Database, DbError> {
            return await open_database()
        }

        async fn add_checked() -> Result<List<Item>, DbError> {
            let db = await open_database()?
            return await db.change_read(sql"insert into item (name) values ($1) returning id, name, price, weight, sold, \"limit\"", "pen", most: 5)
        }

        async fn add_in_block() -> Result<Int, DbError> {
            let db = await open_database()?
            var seen = 0
            await transaction db {
                let found: Result<List<Item>, DbError> = await db.change_read(sql"insert into item (name) values ($1) returning id, name, price, weight, sold, \"limit\"", "pen", most: 5)
                match found {
                    Ok(_) => { seen = 2 }
                    Err(_) => { seen = 1 }
                }
            }?
            return Ok(seen)
        }

        async fn read_in_block() -> Result<Int, DbError> {
            let db = await open_database()?
            var seen = 0
            await transaction db {
                let found: Result<List<Item>, DbError> = await db.read(sql"select id, name, price, weight, sold, \"limit\" from item where name = $1", "pen", most: 5)
                match found {
                    Ok(_) => { seen = 2 }
                    Err(_) => { seen = 1 }
                }
            }?
            return Ok(seen)
        }

        async fn stop_in_block(n: Int) -> Result<Int, DbError> {
            let db = await open_database()?
            await transaction db {
                let _ = await db.change(sql"update item set sold = true where 1 = 1", most: 5)?
                let halves = 10 / n
                let _ = await db.change(sql"update item set sold = false where 1 = 1", most: 5 + halves)?
            }?
            return Ok(1)
        }

        async fn one_in_block() -> Result<Int, DbError> {
            let db = await open_database()?
            var seen = 0
            await transaction db {
                let found: Result<Item?, DbError> = await db.read_one(sql"select id, name, price, weight, sold, \"limit\" from item where id = $1", 1)
                match found {
                    Ok(_) => { seen = 2 }
                    Err(_) => { seen = 1 }
                }
            }?
            return Ok(seen)
        }

        """;

    private static readonly object?[] Good = [1L, "pen", 100L, 1.5, true, 7L];

    [Test]
    private static async Task Answers_become_records_options_and_errors(CancellationToken cancellationToken)
    {
        CoreProgram program = DatabaseCallKit.Answering(DatabaseCallKit.Lower(Program));
        using DatabaseCallKit kit = await DatabaseCallKit.CompileAsync("f47answers", program, cancellationToken).ConfigureAwait(false);
        const string Pen = "Item(id: 1, name: \"pen\", price: 100, weight: Some(1.5), sold: true, limit: Some(7))";
        (string Label, string Function, string Show, LibraryAnswer Answer, object?[] More, string Expected)[] rows =
        [
            ("no rows", "find", "show_items", Rows(), ["w"], "Ok([])"),
            ("one row", "find", "show_items", Rows(Good), ["w"], "Ok([" + Pen + "])"),
            ("missing values", "find", "show_items", Rows(Good, [2L, "", 0L, null, false, null]), ["w"],
                "Ok([" + Pen + ", Item(id: 2, name: \"\", price: 0, weight: None, sold: false, limit: None)])"),
            ("a value above the inner rule", "find", "show_items", Rows(Good, [2L, "x", 101L, null, false, null]), ["w"],
                "Err(row 2, column price: the value does not fit SalePrice where value <= 100)"),
            ("a value below the outer rule", "find", "show_items", Rows([2L, "x", -98765L, null, false, null], Good), ["w"],
                "Err(row 1, column price: the value does not fit Price where value >= 0)"),
            ("a rule on an optional field", "find", "show_items", Rows(Good, Good, [3L, "x", 1L, null, false, -98765L]), ["w"],
                "Err(row 3, column limit: the value does not fit Price where value >= 0)"),
            ("a failure while reading", "find", "show_items", Failed("TooManyRows", "there are more than 100 rows"), ["w"], "Err(there are more than 100 rows)"),
            ("changed rows without rules", "add", "show_added", Rows([3L, "cup"]), ["w"], "Ok([Added(id: 3, name: \"cup\")])"),
            ("a failure passed on by ?", "add", "show_added", Failed("Blocked", "try later"), ["w"], "Err(try later)"),
            ("no single row", "one", "show_one", Rows(), [1L], "Ok(None)"),
            ("a single row", "one", "show_one", Rows(Good), [1L], "Ok(Some(" + Pen + "))"),
            ("a single bad row", "one", "show_one", Rows([1L, "x", 101L, null, false, null]), [1L],
                "Err(row 1, column price: the value does not fit SalePrice where value <= 100)"),
            ("too many for one", "one", "show_one", Failed("TooManyRows", "more than one row fits"), [1L], "Err(more than one row fits)"),
            ("a number of changes", "change_none", "show_count", new LibraryAnswer { Changed = 3 }, [], "changed 3"),
            ("a refused change", "change_none", "show_count", Failed("Refused", "the database said no"), [], "Refused: the database said no"),
        ];
        await RunAsync(rows.Select(row => (row.Label, (Func<Task>)(async () =>
        {
            object? found = await kit.CallAsync(row.Function, [row.Answer, .. row.More]).ConfigureAwait(false);
            Check.Equal(row.Expected, (string?)await kit.CallAsync(row.Show, found).ConfigureAwait(false), "the result as text");
        }))), cancellationToken).ConfigureAwait(false);

        var pretend = new PretendDatabase();
        using DatabaseCallKit connected = await DatabaseCallKit.ConnectAsync("f47checked", DatabaseCallKit.Lower(Program + Checked), pretend, cancellationToken).ConfigureAwait(false);
        const string Broken = "row 1, column price: the value does not fit SalePrice where value <= 100";
        object?[] bad = [1L, "pen", 101L, 1.5, true, 7L];
        (string Label, string Function, string Show, object?[] Row, bool SaveFails, string Events, string Expected)[] steps =
        [
            ("rows that fit are saved", "add_checked", "show_items", Good, false, "open begin commit close", "Ok([" + Pen + "])"),
            ("a broken rule undoes the change", "add_checked", "show_items", bad, false, "open begin rollback close", "Err(" + Broken + ")"),
            ("a failed save is the failure", "add_checked", "show_items", Good, true, "open begin commit rollback close",
                "Err(Saving could not be confirmed. Check the database before retrying.)"),
            ("a block with rows that fit is saved", "add_in_block", "show_count", Good, false, "open begin commit close", "changed 2"),
            ("a block with a broken change_read cannot be saved", "add_in_block", "show_count", bad, false, "open begin rollback close", "BadRow: " + Broken),
            ("a block with a broken read cannot be saved", "read_in_block", "show_count", bad, false, "open begin rollback close", "BadRow: " + Broken),
            ("a block with a broken read_one cannot be saved", "one_in_block", "show_count", bad, false, "open begin rollback close", "BadRow: " + Broken),
        ];
        await RunAsync(steps.Select(step => (step.Label, (Func<Task>)(async () =>
        {
            pretend.Read = _ => PretendDatabase.Rows(["id", "name", "price", "weight", "sold", "limit"], step.Row);
            pretend.SaveError = step.SaveFails ? new InvalidOperationException("not saved") : null;
            pretend.Events.Clear();
            object? found = await connected.CallAsync(step.Function).ConfigureAwait(false);
            Check.Equal(step.Expected, (string?)await connected.CallAsync(step.Show, found).ConfigureAwait(false), "the result as text");
            Check.Equal(step.Events, string.Join(' ', pretend.Events), "what the database was asked to do");
        }))), cancellationToken).ConfigureAwait(false);
        string libraryForm = "use package \"Agni.Sql\"\n" + DatabaseCallKit.Types + (Program + Checked).Replace("await transaction ", "await sql.transaction ", StringComparison.Ordinal);
        foreach (string source in new[] { Program + Checked, libraryForm })
        {
            var provider = new PretendDatabase();
            using DatabaseCallKit stopped = await DatabaseCallKit.ConnectAsync("f47stopped", DatabaseCallKit.Lower(source), provider, cancellationToken).ConfigureAwait(false);
            provider.Events.Clear();
            string stop = string.Empty;
            try
            {
                await stopped.CallAsync("stop_in_block", 0L).ConfigureAwait(false);
            }
            catch (Exception caught) when (caught.GetType().Name == nameof(AgniStopException))
            {
                stop = caught.Message;
            }

            Check.Contains("Agni stopped this call: division by zero in 10 / 0", stop);
            Check.Equal("open begin rollback close", string.Join(' ', provider.Events), "the transaction is undone before the caller gets the error");
        }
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
            ("None and empty lists written in the function", "change_none", [], "row 1|2.5|False||none|none|[]|[]"),
        ];
        await RunAsync(rows.Select(row => (row.Label, (Func<Task>)(async () =>
        {
            var values = (LibraryValues)(await kit.CallAsync(row.Function, [null, .. row.More]).ConfigureAwait(false))!;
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

                return await db.change_many(sql"insert into item (name, price) values ($1, $2)", items, most: 1000)
            }
            """;
        using DatabaseCallKit kit = await DatabaseCallKit.CompileAsync("f47rows", DatabaseCallKit.GivingValues(DatabaseCallKit.Lower(Source)), cancellationToken).ConfigureAwait(false);
        foreach ((long times, string expected) in new[] { (0L, ""), (1L, "a|5"), (3L, "a|5;a|none;a|none") })
        {
            var values = (LibraryValues)(await kit.CallAsync("load", null, "a", times).ConfigureAwait(false))!;
            Check.Equal(expected, string.Join(';', values.Rows.Select(Shown)), "the rows of " + times);
            Check.Equal(0, values.Row.Count, "nothing is left over");
        }
    }

    [Test]
    private static async Task Every_database_step_is_written_as_working_code(CancellationToken cancellationToken)
    {
        CoreProgram program = DatabaseCallKit.Lower(Program + Checked);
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
            .Where(m => m.Parent.Kind == HandleKind.TypeReference && reader.GetString(reader.GetTypeReference((TypeReferenceHandle)m.Parent).Name) == nameof(LibraryHandle))
            .Select(m => reader.GetString(m.Name)).Distinct().Order(StringComparer.Ordinal)];
        Check.Equal("Ask Begin Choose Fail OpenLibrary Save Undo", string.Join(' ', called), "the runtime methods in use");
        var texts = new HashSet<string>(StringComparer.Ordinal);
        for (UserStringHandle handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = reader.GetNextHandle(handle))
        {
            texts.Add(reader.GetUserString(handle));
        }

        foreach (string expected in new[] { "Agni.Postgres", "select id, name, price, weight, sold, \"limit\" from item where name = $1",
            "select id , name , price , weight , sold , \"limit\" from item where name = $1", "insert into item ( name , price ) values ( $1 , $2 )",
            "update item set price = $1 , weight = $2 , sold = $3 , name = $4 , \"limit\" = $5 , note = $6 where id = any ( $7 ) and name = any ( $8 )", "verb:insert", "table:item", "columns:name", "columns:price", "id:Int", "price:Int", "weight:Float?", "limit:Int?", "sold:Bool" })
        {
            Check.True(texts.Contains(expected), "the program carries the text " + expected);
        }

        CoreProgram split = DatabaseCallKit.Lower("use package \"Agni.Postgres\"\nasync fn main() { let opened = await postgres.open() }");
        string saved = new DatabaseDescription(DatabaseEngine.Postgres, true, []).ToText();
        split = split with { Database = DatabaseCallKit.Settings with { Saved = saved } };
        using DatabaseCallKit splitKit = await DatabaseCallKit.CompileAsync("f47split", split, cancellationToken).ConfigureAwait(false);
        using var splitImage = new PEReader(File.OpenRead(splitKit.ProgramPath));
        MetadataReader splitMetadata = splitImage.GetMetadataReader();
        var splitTexts = new HashSet<string>(StringComparer.Ordinal);
        for (UserStringHandle handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = splitMetadata.GetNextHandle(handle))
        {
            splitTexts.Add(splitMetadata.GetUserString(handle));
        }

        Check.True(splitTexts.Contains("Agni.Postgres") && splitTexts.Contains(saved), "the opening carries the provider and the saved answer");
        Check.True(!splitTexts.Contains("Agni.Database") && !splitTexts.Contains("postgresql"), "the opening omits the former runtime name and settings value");

        Outcome<ReferenceCatalog> linkedCatalog = await ReferenceCatalog.OpenAsync(TargetProfiles.Default, ProcessRun.DotnetRoot()!,
            [typeof(LibraryHandle).Assembly.Location, Path.Combine(AppContext.BaseDirectory, "libraries", "Agni.Sql.dll"), Path.Combine(AppContext.BaseDirectory, "libraries", "Agni.Postgres.dll")], cancellationToken).ConfigureAwait(false);
        using ReferenceCatalog linkedReferences = linkedCatalog.Value;
        Outcome<ProgramWriter> linked = CodeGenerator.Generate(split, linkedReferences, TargetProfiles.Default, "f47linked", allowLibrary: true, linksLibraries: true);
        Check.True(linked.Succeeded, string.Join(" ", linked.Problems));
        ProgramFiles linkedFiles = await linked.Value.SaveAsync(Path.GetDirectoryName(splitKit.ProgramPath)!, cancellationToken).ConfigureAwait(false);
        using var linkedImage = new PEReader(File.OpenRead(linkedFiles.ProgramPath));
        MetadataReader linkedMetadata = linkedImage.GetMetadataReader();
        string[] members = [.. linkedMetadata.MemberReferences.Select(handle => linkedMetadata.GetString(linkedMetadata.GetMemberReference(handle).Name))];
        Check.True(members.Contains("OpenLinked", StringComparer.Ordinal) && !members.Contains("OpenLibrary", StringComparer.Ordinal), "a built program names its library directly");
        Check.True(linkedMetadata.TypeReferences.Select(linkedMetadata.GetTypeReference).Any(type => linkedMetadata.GetString(type.Name) == "LibraryStart" && linkedMetadata.GetString(type.Namespace) == "Agni.Postgres"), "the start of the library is linked");

        using CodeGenKit sample = CodeGenKit.Open("f50drafts");
        ProgramFiles drafts = await sample.CompileOrFailAsync(Drafts, "f50drafts.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult printed = await sample.RunAsync(drafts, cancellationToken, sampleLibrary: true).ConfigureAwait(false);
        Check.Equal(0, printed.ExitCode, printed.Error);
        Check.Equal("room for one: Full\n[Line(number: 1, line: \"apple\"), Line(number: 3, line: \"avocado\")]\nTooManyRows\nSome(Line(number: 2, line: \"pear\")) None\n3 of 3, last avocado\nBadRow\n", printed.Output, "what the program printed");
    }

    [Test]
    private static async Task Modules_keep_their_database_calls(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("f47modules");
        try
        {
            string entry = Path.Combine(folder, "app.agni");
            await File.WriteAllTextAsync(entry, "use shop\n\nfn main() {\n    print(\"hi\")\n}\n", cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(folder, "shop.agni"), DatabaseCallKit.Types + Program, cancellationToken).ConfigureAwait(false);
            Agni.Semantics.CheckedProgram modules = await ProgramLoader.LoadAsync(entry, cancellationToken, database: DatabaseCallKit.Settings).ConfigureAwait(false);
            Check.True(!modules.HasErrors, DiagnosticText.Format(modules.AllDiagnostics));
            CoreProgram program = CoreLowering.Lower(modules);
            Check.Equal("postgresql", program.Database!.Values["kind"], "the settings reach the program");
            CompileResult build = await AgniCompiler.CompileAsync(modules, Path.Combine(folder, "out"), TargetProfiles.Default,
                ProcessRun.DotnetRoot()!, allowLibrary: false, cancellationToken).ConfigureAwait(false);
            Check.True(build.Succeeded, string.Join(" ", build.Problems));
            string output = Path.GetDirectoryName(build.Files!.ProgramPath)!;
            Check.SameItems(["Agni.Sql.dll", "Agni.Postgres.dll"], Directory.EnumerateFiles(output, "Agni.Sql*.dll")
                .Concat(Directory.EnumerateFiles(output, "Agni.Postgres.dll")).Select(static path => Path.GetFileName(path)), "a legacy database call ships only its SQL runtime and provider");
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
        CoreProgram program = DatabaseCallKit.Lower(Program + Checked + "async fn main() {\n    print(\"before\")\n    let found = await open_database()\n    print(\"after\")\n}\n");
        using var output = new StringWriter { NewLine = "\n" };
        CoreRunResult run = await CoreInterpreter.RunMainAsync(program, output, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.HandleCall, run.Outcome, "the outcome");
        Check.Equal(CoreHandleNames.NotInterpreted, run.StopMessage, "the message");
        Check.Equal("before\n", output.ToString(), "what was printed");
        (string Function, string Part, bool Present)[] rows =
        [
            ("connect", "(await (library-call Agni.Database.Open))", true),
            ("find", "(await (library-call Agni.Database.read \"select id, name, price, weight, sold, \\\"limit\\\" from item where name = $1\" [id:Int, name:Text, price:Int, weight:Float?, sold:Bool, limit:Int?] db $t1 100))", true),
            ("one", "$t1 1))", true),
            ("chosen", "(library Choose with_limit ", true),
            ("chosen", "(library Choose for_user db ", true),
            ("find", "(library Fail ", false),
            ("add", "(library-call Begin", false),
            ("add", "(library-call Save", false),
            ("add_checked", "(library-call Begin", true),
            ("add_checked", "(library-call Save", true),
            ("add_checked", "(library-call Undo", true),
            ("add_checked", "(library Fail ", false),
            ("add_in_block", "(library Fail ", true),
            ("read_in_block", "(library Fail ", true),
            ("one_in_block", "(library Fail ", true),
        ];
        foreach ((string function, string part, bool present) in rows)
        {
            string printed = CoreKit.Printed(program, function);
            Check.True(printed.Contains(part, StringComparison.Ordinal) == present, $"{function} {(present ? "has" : "does not have")} {part}:\n{printed}");
        }
    }

    private static LibraryAnswer Rows(params object?[][] rows) => new() { Rows = rows };

    private static LibraryAnswer Failed(string kind, string message) => new() { Failure = new LibraryFailure(kind, message) };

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
