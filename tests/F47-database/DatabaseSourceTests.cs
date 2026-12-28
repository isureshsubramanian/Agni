using Agni.Sql.Checks;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.Tests.Foundation;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.DatabaseGroup;

internal static class DatabaseSourceTests
{
    private const string Sql = TransactionKit.Sql;

    private const string Sqlite = "use package \"Agni.Sqlite\"\n";

    private const string Select = "select id, name, price from item where id = $1";

    private const string Types = Sql
        + "type Price = Int where value >= 0\n\n"
        + "record Item { id: Int, name: Text, price: Price? }\n\n"
        + "record NewItem { name: Text, price: Int }\n\n"
        + "record Tagged { id: Int, tags: List<Text> }\n\n";

    private static readonly LibrarySettings Describing = Database.DatabaseCallKit.SettingsFor(DatabaseEngine.Sqlite);

    private static CheckedFile CheckWith(string source, LibrarySettings? settings) =>
        Checker.Check(Parser.Parse(new SourceFile("test.agni", source)), null, settings);

    private static string Function(string body) => Types + "async fn work(db: sql.Database, word: Text, ids: List<Int>, fresh: List<NewItem>) -> Result<Int, sql.DbError> {\n    " + body.Replace("\n", "\n    ", StringComparison.Ordinal) + "\n    return Ok(0)\n}\n";

    [Test(Smoke = true)]
    private static Task A_command_is_one_token_and_sql_stays_a_name(CancellationToken cancellationToken)
    {
        foreach ((string text, string? value) in (ValueTuple<string, string?>[])
        [
            ("sql\"select 1\"", "select 1"),
            ("sql\"\"", ""),
            ("sql\"a {b} \\\"c\\\" \\u{1F600} \\\\\"", "a {b} \"c\" \U0001F600 \\"),
            ("sql", null),
            ("mysql", null),
        ])
        {
            cancellationToken.ThrowIfCancellationRequested();
            string source = "fn main() {\n    let x = " + text + "\n}\n";
            SyntaxTree tree = Parser.Parse(new SourceFile("test.agni", source));
            Check.Equal(0, tree.Diagnostics.Count, text + " has no syntax error");
            SyntaxToken? token = tree.Root.DescendantTokens().FirstOrDefault(static t => t.Kind == TokenKind.CheckedTextLiteral);
            Check.Equal(value, token?.Token.TextValue, text);
            Check.Equal(value is not null, tree.Root.DescendantNodesAndSelf().Any(static n => n.Kind == SyntaxKind.CheckedTextExpression), text + " makes a command node");
            Check.Equal(source, Formatter.Format(tree), text + " is kept by the formatter");
        }

        SyntaxTree open = Parser.Parse(new SourceFile("test.agni", "fn main() {\n    let x = sql\"select\n}\n"));
        Check.True(open.Diagnostics.Count == 1 && open.Diagnostics[0].Code == DiagnosticCodes.TextNotClosed.Code, "a command that is not closed");
        return Task.CompletedTask;
    }

    [Test(Smoke = true)]
    private static Task Right_programs_are_accepted_and_described(CancellationToken cancellationToken)
    {
        const string Read = "sql\"" + Select + "\"";
        Problems wrong = new();
        foreach ((string label, string body, string expected) in (ValueTuple<string, string, string>[])
        [
            ("rows from the let type", $"let items: List<Item> = await db.read({Read}, 1, most: 10)?", "read|1|Item|Int|id Int,name Text,price Int?"),
            ("rows from a whole Result", $"let items: Result<List<Item>, sql.DbError> = await db.read({Read}, 1, most: 10)", "read|1|Item|Int|id Int,name Text,price Int?"),
            ("brackets around await", $"let items: List<Item> = (await db.read({Read}, 1, most: 10))?", "read|1|Item|Int|id Int,name Text,price Int?"),
            ("one row", $"let item: Item? = await db.read_one({Read}, ids[0])?", "read_one|1|Item|Int|id Int,name Text,price Int?"),
            ("a match arm with a known type", $"let items: List<Item> = match word {{\n    \"a\" => await db.read({Read}, 1, most: 10)?\n    _ => []\n}}", "read|1|Item|Int|id Int,name Text,price Int?"),
            ("a change", "let n = await db.change(sql\"update item set price = $2 where id = $1\", 1, 5, most: 1)?\nprint(\"{n}\")", "change|2||Int,Int|"),
            ("a change that gives rows", $"let made: List<Item> = await db.change_read(sql\"insert into item (name) values ($1) returning id, name, price\", word, most: 1)?", "change_read|1|Item|Text|id Int,name Text,price Int?"),
            ("many rows", "let n = await db.change_many(sql\"insert into item (name, price) values ($1, $2)\", fresh, most: 1000)?\nprint(\"{n}\")", "change_many|1|NewItem|Text,Int|"),
            ("a list as a value", "let items: List<Item> = await db.read(sql\"select id, name, price from item where id in ($1)\", ids, most: 10)?", "read|1|Item|Int|id Int,name Text,price Int?"),
            ("a list of a type with a rule", "let prices: List<Price> = [1, 2]\nlet items: List<Item> = await db.with_limit(3_600).read(sql\"select id, name, price from item where price in ($1)\", prices, most: 1)?", "read|1|Item|Int|id Int,name Text,price Int?"),
            ("a value that may be absent, and $1 twice", "let p: Price? = None\nlet items: List<Item> = await db.read(sql\"select id, name, price from item where price = $1 or $1 = $2\", p, 1, most: 10)?", "read|2|Item|Int?,Int|id Int,name Text,price Int?"),
        ])
        {
            cancellationToken.ThrowIfCancellationRequested();
            wrong.Try(() =>
            {
                CheckedFile file = CheckWith(Function(body), Describing);
                Check.True(!file.AllDiagnostics.Any(), label + ": expected no diagnostics but got:\n" + DiagnosticText.Format(file.AllDiagnostics));
                HandleCall call = file.HandleCalls.Values.Single(static c => c.Function!.Waits);
                CheckedTextUse use = file.CheckedTexts.Single();
                Check.Equal(expected, $"{call.Function!.Name}|{call.Values.Count}|{call.Row}|{string.Join(",", use.Values)}|{string.Join(",", (use.Fields ?? []).Select(static f => f.Name + " " + f.Type))}", label);
                Check.Equal(!call.Function!.HasMost, call.Most is null, label + ": most");
            });
        }

        wrong.Report();

        CheckedFile program = CheckWith(
            Sqlite + Types + "async fn find(db: sql.Database) -> Result<List<Item>, sql.DbError> {\n    let mine = db.for_user(\"ann\").with_limit(seconds: 120)\n    return await mine.read(sql\"select id, name, price from item\", most: 100)\n}\n\n"
            + "async fn main() {\n    match await sqlite.open() {\n        Ok(db) => {\n            let found: Result<List<Item>, sql.DbError> = await find(db)\n            print(\"{found}\")\n        }\n        Err(problem) => print(\"no connection: {problem} {problem.kind} {problem.message}\")\n    }\n}\n",
            Describing);
        Check.True(!program.AllDiagnostics.Any(), "a whole program:\n" + DiagnosticText.Format(program.AllDiagnostics));
        Check.Equal("for_user,open,read,with_limit", string.Join(",", program.HandleCalls.Values.Select(static c => c.Function?.Name ?? "open").Order(StringComparer.Ordinal)), "all kinds of calls are noted");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Wrong_calls_are_refused_at_the_right_place(CancellationToken cancellationToken)
    {
        const string Rows = "let items: List<Item> = await db.read(";
        Problems wrong = new();
        foreach ((string label, string body, DiagnosticCodeInfo code, string underlined, string message) in (ValueTuple<string, string, DiagnosticCodeInfo, string, string>[])
        [
            ("ordinary text", Rows + "\"select 1\", most: 1)?", DiagnosticCodes.DatabaseCommandNotSql, "\"select 1\"", "Write sql in front of the quote"),
            ("text with a value inserted", Rows + "\"select {word}\", most: 1)?", DiagnosticCodes.DatabaseCommandNotSql, "\"select {word}\"", "nothing is inserted into it with { }"),
            ("a variable", Rows + "word, most: 1)?", DiagnosticCodes.DatabaseCommandNotSql, "word", "A variable is refused"),
            ("no command", Rows + "most: 1)?", DiagnosticCodes.DatabaseCommandNotSql, "(most: 1)", "The command is missing"),
            ("a brace after an escape", Rows + "sql\"select \\\"a\\\" {word}\", most: 1)?", DiagnosticCodes.SqlCommandHasBraces, "{", "has no { }"),
            ("a command as a value", "let x = sql\"select 1\"\nprint(\"{x}\")", DiagnosticCodes.SqlCommandMisplaced, "sql\"select 1\"", "not a text"),
            ("too few values", Rows + "sql\"select a from b where c = $1 and d = $2\", 1, most: 1)?", DiagnosticCodes.DatabaseValueCount, "(sql\"select a from b where c = $1 and d = $2\", 1, most: 1)", "needs 2 values, but this call gives 1"),
            ("too many values", Rows + "sql\"select 1\", 1, most: 1)?", DiagnosticCodes.DatabaseValueCount, "(sql\"select 1\", 1, most: 1)", "takes no values, but this call gives 1."),
            ("a list outside in", Rows + "sql\"select a from \\u{1F600} where c = $1\", ids, most: 1)?", DiagnosticCodes.SqlCommandRefused, "$1", "Put the list marker alone inside the parentheses after IN."),
            ("a list of records as a value", Rows + "sql\"select a from b where c in ($1)\", fresh, most: 1)?", DiagnosticCodes.DatabaseValueWrong, "fresh", "A List<NewItem> cannot be given to a command"),
            ("a value with a name", Rows + "sql\"select a from b where c = $1\", id: 1, most: 1)?", DiagnosticCodes.DatabaseValueWrong, "id", "Only 'most:' has a name here"),
            ("no most", Rows + "sql\"select 1\")?", DiagnosticCodes.DatabaseMostWrong, "read", "write 'most:' last"),
            ("most on read_one", "let item: Item? = await db.read_one(sql\"select 1\", most: 1)?", DiagnosticCodes.DatabaseMostWrong, "most: 1", "'read_one' reads one row"),
            ("most before a value", Rows + "sql\"select $1\", most: 1, 5)?", DiagnosticCodes.DatabaseMostWrong, "most: 1", "as the last thing"),
            ("most is a text", Rows + "sql\"select 1\", most: word)?", DiagnosticCodes.TypeMismatch, "word", "'most:' is a number of rows, an Int"),
            ("a command that is not allowed", Rows + "sql\"select '\\\\' as a, drop\", most: 1)?", DiagnosticCodes.SqlCommandRefused, "drop", "'drop' is not allowed here."),
            ("a change in a read", Rows + "sql\"delete from item\", most: 1)?", DiagnosticCodes.SqlCommandRefused, "delete", "Write a select command here."),
            ("rows of an unknown type", "let items = await db.read(sql\"select 1\", most: 1)?\nprint(\"{items}\")", DiagnosticCodes.DatabaseRowTypeUnknown, "db.read(sql\"select 1\", most: 1)", "let items: List<Item>"),
            ("rows that are no record", "let items: List<Int> = await db.read(sql\"select 1\", most: 1)?", DiagnosticCodes.DatabaseRowTypeWrong, "db.read(sql\"select 1\", most: 1)", "Int is not one"),
            ("a field a row cannot hold", "let items: List<Tagged> = await db.read(sql\"select 1\", most: 1)?", DiagnosticCodes.DatabaseRowTypeWrong, "db.read(sql\"select 1\", most: 1)", "The field 'tags' of 'Tagged' is a List<Text>"),
            ("many rows with another number of fields", "let n = await db.change_many(sql\"insert into item (name) values ($1)\", fresh, most: 1)?\nprint(\"{n}\")", DiagnosticCodes.DatabaseValueCount, "(sql\"insert into item (name) values ($1)\", fresh, most: 1)", "'NewItem' has 2 fields"),
            ("many rows that are no records", "let n = await db.change_many(sql\"insert into item (id) values ($1)\", ids, most: 1)?\nprint(\"{n}\")", DiagnosticCodes.DatabaseRowTypeWrong, "ids", "Each item of the list is a record"),
            ("a time limit of zero", "let slow = db.with_limit(0)", DiagnosticCodes.DatabaseLimitWrong, "0", "at least 1 second"),
            ("a time limit below zero", "let slow = db.with_limit(-5)", DiagnosticCodes.DatabaseLimitWrong, "-5", "at least 1 second"),
            ("a time limit above one hour", "let slow = db.with_limit(3_601)", DiagnosticCodes.DatabaseLimitWrong, "3_601", "at most 3,600 seconds"),
            ("most is zero", Rows + "sql\"select 1\", most: 0)?", DiagnosticCodes.DatabaseMostWrong, "0", "at least 1 row"),
            ("most below zero in a change", "let n = await db.change(sql\"delete from item where id = 1\", most: -5)?\nprint(\"{n}\")", DiagnosticCodes.DatabaseMostWrong, "-5", "this may change"),
            ("a list of Floats as a value", "let floats = [1.5]\n" + Rows + "sql\"select a from b where c in ($1)\", floats, most: 1)?", DiagnosticCodes.DatabaseValueWrong, "floats", "A List<Float> cannot be given to a command"),
            ("a user who is a number", "let mine = db.for_user(5)", DiagnosticCodes.TypeMismatch, "5", "Parameter 'name' of 'for_user' is Text"),
            ("an unknown function", "let x = db.raed(1)", DiagnosticCodes.UnknownName, "raed", "Did you mean '.read(...)'?"),
        ])
        {
            cancellationToken.ThrowIfCancellationRequested();
            string source = (label == "a command as a value" ? "use package \"Agni.Sql\"\n" : string.Empty) + Function(body);
            wrong.Try(() => Refused(label, source, Describing, code, underlined, message));
        }

        wrong.Report();

        LibrarySettings readOnly = Database.DatabaseCallKit.SettingsFor(DatabaseEngine.Sqlite, changes: false);
        const string Update = "let n = await db.change(sql\"update item set price = 1 where id = 1\", most: 1)?\nprint(\"{n}\")";
        Refused("changes are off", Function(Update), readOnly, DiagnosticCodes.DatabaseChangesOff, "change", "write changes = true");
        Refused("no section, said once", Function(Update + "\n" + Update.Replace("let n", "let m", StringComparison.Ordinal).Replace("{n}", "{m}", StringComparison.Ordinal)), null, DiagnosticCodes.DatabaseSectionMissing, "change", "Add a [database] section");
        Refused("no section, in a library", Function(Update), null, DiagnosticCodes.DatabaseSectionMissing, "change", "A library cannot use a database");
        Refused("a failure whose success is not known", "use package \"Agni.Sql\"\n\nfn or_else<T>(answer: Result<T, sql.DbError>, other: T) -> T {\n    return match answer {\n        Ok(x) => x\n        Err(_) => other\n    }\n}\n\nfn f(e: sql.DbError) -> Int {\n    return or_else(Err(e), 7)\n}\n",
            Describing, DiagnosticCodes.CaseTypeNotKnown, "Err", "Result<Int, sql.DbError>");
        return Task.CompletedTask;
    }

    [Test]
    private static Task A_database_stays_a_parameter_a_local_or_a_result(CancellationToken cancellationToken)
    {
        Problems wrong = new();
        foreach ((string label, string source, DiagnosticCodeInfo code, string underlined) in (ValueTuple<string, string, DiagnosticCodeInfo, string>[])
        [
            ("a field", "record Shop { db: sql.Database }\n", DiagnosticCodes.DatabaseMisplaced, "sql.Database"),
            ("a list type", "fn f(xs: List<sql.Database>) {\n}\n", DiagnosticCodes.DatabaseMisplaced, "sql.Database"),
            ("a type that may be absent", "fn f(x: sql.Database?) {\n}\n", DiagnosticCodes.DatabaseMisplaced, "sql.Database?"),
            ("the failure of a Result", "fn f(x: Result<Int, sql.Database>) {\n}\n", DiagnosticCodes.DatabaseMisplaced, "sql.Database"),
            ("a list value", "fn f(db: sql.Database) {\n    let xs = [db]\n}\n", DiagnosticCodes.DatabaseMisplaced, "[db]"),
            ("an absent value", "fn f(db: sql.Database) {\n    let x = Some(db)\n}\n", DiagnosticCodes.DatabaseMisplaced, "Some(db)"),
            ("a type parameter", "fn same<T>(x: T) -> T {\n    return x\n}\n\nfn f(db: sql.Database) {\n    let x = same(db)\n}\n", DiagnosticCodes.DatabaseMisplaced, "same(db)"),
            ("compared", "fn f(db: sql.Database) -> Bool {\n    return db == db\n}\n", DiagnosticCodes.DatabaseUsedAsValue, "=="),
            ("in a text", "fn f(db: sql.Database) {\n    print(\"{db}\")\n}\n", DiagnosticCodes.DatabaseUsedAsValue, "db"),
            ("a Result in a text", Sqlite + "async fn f() {\n    print(\"{await sqlite.open()}\")\n}\n", DiagnosticCodes.DatabaseUsedAsValue, "await sqlite.open()"),
            ("made by hand", "fn f() {\n    let db = sql.Database()\n}\n", DiagnosticCodes.DatabaseUsedAsValue, "Database"),
            ("a library error made by hand", "fn f() {\n    let e = sql.DbError(\"a\", \"b\")\n}\n", DiagnosticCodes.DatabaseUsedAsValue, "DbError"),
            ("a library error changed by hand", "fn f(problem: sql.DbError) -> sql.DbError {\n    var mine = problem\n    mine.kind = \"NotAllowed\"\n    return mine\n}\n", DiagnosticCodes.DatabaseUsedAsValue, "mine.kind"),
            ("a library error changed through mut", "fn f(mut problem: sql.DbError) {\n    problem.message = \"mine\"\n}\n", DiagnosticCodes.DatabaseUsedAsValue, "problem.message"),
            ("a library error given field by field to mut", "fn clear(mut text: Text) {\n    text = \"mine\"\n}\n\nfn f(problem: sql.DbError) -> sql.DbError {\n    var mine = problem\n    clear(mut mine.kind)\n    return mine\n}\n", DiagnosticCodes.DatabaseUsedAsValue, "mine.kind"),
            ("kept by a sequence", "fn f(db: sql.Database) -> Seq<Int> {\n    yield 1\n}\n", DiagnosticCodes.DatabaseMisplaced, "sql.Database"),
            ("in a promise", "fn fits(db: sql.Database) -> Bool {\n    return true\n}\n\nfn f(db: sql.Database) -> Int\n    requires fits(db.with_limit(1))\n{\n    return 1\n}\n", DiagnosticCodes.PromiseHasSideEffect, "with_limit"),
            ("captured in parallel", "async fn count(db: sql.Database) -> Int {\n    return 1\n}\n\nasync fn f(db: sql.Database) {\n    let (a, b) = await parallel { count(db), count(db) }\n    print(\"{a}{b}\")\n}\n", DiagnosticCodes.DatabaseInParallel, "db"),
            ("kept in an inline function", "fn count(db: sql.Database) -> Int {\n    let _ = db.for_user(\"ann\")\n    return 1\n}\n\nfn f(db: sql.Database) {\n    let step = fn() -> Int { count(db) }\n    print(\"{step()}\")\n}\n", DiagnosticCodes.DatabaseMisplaced, "fn() -> Int { count(db) }"),
            ("waited for in parallel, inside a function", Sqlite + "async fn count() -> Int {\n    match await sqlite.open() {\n        Ok(_) => return 1\n        Err(_) => return 0\n    }\n}\n\nasync fn f(xs: List<Int>) {\n    let all = await parallel for x in xs {\n        count()\n    }\n    print(\"{all}\")\n}\n", DiagnosticCodes.DatabaseInParallel, "count()"),
        ])
        {
            cancellationToken.ThrowIfCancellationRequested();
            wrong.Try(() => Refused(label, Sql + source, Describing, code, underlined, string.Empty));
        }

        wrong.Report();

        return Task.CompletedTask;
    }

    [Test]
    private static Task Commands_are_compared_with_the_saved_description(CancellationToken cancellationToken)
    {
        const string Read = "let items: List<Item> = await db.read(sql\"" + Select + "\", VALUE, most: 10)?";
        const string Write = "delete from item where id = $1";
        DescribedColumn[] columns = [new("id", "bigint", false), new("name", "text", false), new("price", "bigint", true)];
        DatabaseDescription described = new(DatabaseEngine.Sqlite, true, [new DescribedCommand(Select, SqlUse.Read, ["bigint"], columns), new DescribedCommand(Write, SqlUse.Change, ["bigint"], [])]);
        LibrarySettings settings = Database.DatabaseCallKit.SavedFor(described);
        string right = Function(Read.Replace("VALUE", "1", StringComparison.Ordinal));
        string old = right.Replace(Sql, string.Empty, StringComparison.Ordinal).Replace("sql.Database", "Database", StringComparison.Ordinal)
            .Replace("sql.DbError", "DbError", StringComparison.Ordinal);
        CheckedFile legacy = CheckWith(old, settings);
        Check.Equal(2, legacy.AllDiagnostics.Count(diagnostic => diagnostic.Code == DiagnosticCodes.OldDatabaseSyntax.Code));
        CheckedFile migrated = CheckWith(ApplySafeFixes(legacy), settings);
        Check.True(!migrated.AllDiagnostics.Any(), "the existing saved answers still fit:\n" + DiagnosticText.Format(migrated.AllDiagnostics));
        Check.Equal(settings.Saved, migrated.LibrarySettings?.Saved);
        Check.Equal(Select, migrated.CheckedTexts.Single().Written);
        CheckedFile accepted = CheckWith(right, settings);
        Check.True(!accepted.AllDiagnostics.Any(), "a described command:\n" + DiagnosticText.Format(accepted.AllDiagnostics));
        string change = Function("let n = await db.change(sql\"" + Write + "\", 1, most: 1)?\nprint(\"{n}\")");
        Problems wrong = new();
        foreach ((string label, string source, LibrarySettings used, DiagnosticCodeInfo code, string message) in (ValueTuple<string, string, LibrarySettings, DiagnosticCodeInfo, string>[])
        [
            ("no file", right, settings with { Saved = null }, DiagnosticCodes.DatabaseCommandNotDescribed, "Run 'agni database check'"),
            ("a file of another database", right, settings with { Values = Database.DatabaseCallKit.Settings.Values }, DiagnosticCodes.DatabaseCommandNotDescribed, "another kind of database"),
            ("a changed command", right.Replace("select id,", "select  id,", StringComparison.Ordinal), settings, DiagnosticCodes.DatabaseCommandNotDescribed, "new or changed"),
            ("a value of another type", Function(Read.Replace("VALUE", "word", StringComparison.Ordinal)), settings, DiagnosticCodes.DatabaseCommandDoesNotFit, "Value 1 is Text, but the database expects Int."),
            ("a column that may be empty", right, Database.DatabaseCallKit.SavedFor(described with { Commands = [new DescribedCommand(Select, SqlUse.Read, ["bigint"], [columns[0], columns[1] with { MayBeEmpty = true }, columns[2]])] }), DiagnosticCodes.DatabaseCommandDoesNotFit, "The column name may be empty"),
            ("no record of changes", change, Database.DatabaseCallKit.SavedFor(described with { HasChangeRecord = false }), DiagnosticCodes.DatabaseChangeRecordMissing, "record of changes"),
        ])
        {
            cancellationToken.ThrowIfCancellationRequested();
            wrong.Try(() => Refused(label, source, used, code, null, message));
        }

        wrong.Report();

        return Task.CompletedTask;
    }

    [Test]
    private static Task Waiting_and_slow_use_are_pointed_out(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string Body = "let items: Result<List<Item>, sql.DbError> = await db.read(sql\"select 1\", most: 100_000)";
        string right = Function(Body);
        CheckedFile noAwait = CheckWith(right.Replace("await ", string.Empty, StringComparison.Ordinal), Describing);
        Diagnostic missing = Only(noAwait, DiagnosticCodes.AwaitMissing);
        Check.Contains("'await db.read(...)'", missing.Message);
        Check.Equal(0, missing.Related.Count, "a built-in function has no place of declaration");
        Check.Equal(right, ApplySafeFixes(noAwait), "the fix writes 'await'");
        CheckedFile notAsync = CheckWith(Sqlite + "fn main() {\n    let db = sqlite.open()\n}\n", Describing);
        Check.Equal(Sqlite + "async fn main() {\n    let db = await sqlite.open()\n}\n", FixApplier.Apply(notAsync.Tree.File, [.. notAsync.AllDiagnostics.Select(static d =>
            new Diagnostic(d.Code, d.Severity, d.Message, d.Location, d.Related, [.. d.Fixes.Select(static f => new SuggestedFix(f.Title, f.Edits, true))]))]).Text, "'async' and 'await' together");

        Problems wrong = new();
        foreach ((string label, string body, DiagnosticCodeInfo code, string underlined) in (ValueTuple<string, string, DiagnosticCodeInfo, string>[])
        [
            ("a read in a for loop", "for id in ids {\n    let item: Item? = await db.read_one(sql\"select $1\", id)?\n    print(\"{item}\")\n}", DiagnosticCodes.DatabaseReadInLoop, "db.read_one"),
            ("a read in two loops is said once", "for id in ids {\n    while id > 0 {\n        let one: List<Item> = await db.read(sql\"select 1\", most: 1)?\n        print(\"{one}\")\n    }\n}", DiagnosticCodes.DatabaseReadInLoop, "db.read"),
            ("very many rows", "let all: List<Item> = await db.read(sql\"select 1\", most: 100_001)?", DiagnosticCodes.DatabaseMostVeryLarge, "100_001"),
            ("very many changes", "let n = await db.change(sql\"delete from item where price = 0\", most: 200_000)?\nprint(\"{n}\")", DiagnosticCodes.DatabaseMostVeryLarge, "200_000"),
        ])
        {
            CheckedFile file = CheckWith(Function(body), Describing);
            wrong.Try(() => Refused(label, Function(body), Describing, code, underlined, string.Empty));
            wrong.Try(() => Check.True(!file.HasErrors, label + " is a warning, not an error"));
        }

        wrong.Report();

        return Task.CompletedTask;
    }

    [Test]
    private static async Task Every_file_of_a_program_gets_the_settings(CancellationToken cancellationToken)
    {
        string folder = Directory.CreateTempSubdirectory("agni-f47-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "store.agni"), Sql + "pub record Item { id: Int }\n\n// Loads all items.\npub async fn load(db: sql.Database) -> Result<List<Item>, sql.DbError> {\n    return await db.read(sql\"select id from item\", most: 5)\n}\n", cancellationToken).ConfigureAwait(false);
            string main = Path.Combine(folder, "main.agni");
            await File.WriteAllTextAsync(main, Sqlite + "use store\n\nasync fn main() {\n    match await sqlite.open() {\n        Ok(db) => print(\"{await store.load(db)}\")\n        Err(e) => print(\"{e}\")\n    }\n}\n", cancellationToken).ConfigureAwait(false);
            CheckedProgram program = await ProgramLoader.LoadAsync(main, cancellationToken, database: Describing).ConfigureAwait(false);
            Check.True(!program.AllDiagnostics.Any(), DiagnosticText.Format(program.AllDiagnostics));
            Check.Equal("select id from item", program.Files["store"].CheckedTexts.Single().Written, "the command of the other file");
            CheckedProgram without = await ProgramLoader.LoadAsync(main, cancellationToken).ConfigureAwait(false);
            Check.True(without.AllDiagnostics.All(static d => d.Code == DiagnosticCodes.DatabaseSectionMissing.Code) && without.HasErrors, DiagnosticText.Format(without.AllDiagnostics));

            string splitStore = await File.ReadAllTextAsync(Path.Combine(folder, "store.agni"), cancellationToken).ConfigureAwait(false);
            const string Entry = """
                use store
                use package "Agni.Sqlite"

                async fn main() {
                    match await sqlite.open() {
                        Ok(db) => print("{await store.load(db)}")
                        Err(e) => print("{e}")
                    }
                }
                """;
            foreach (bool secondProvider in new[] { false, true })
            {
                string store = secondProvider ? "use package \"Agni.Postgres\"\n" + splitStore
                    + "\nasync fn connect() { let opened = await postgres.open() }\n" : splitStore;
                await File.WriteAllTextAsync(Path.Combine(folder, "store.agni"), store, cancellationToken).ConfigureAwait(false);
                CheckedProgram split = await ProgramLoader.LoadAsync(main, Entry, cancellationToken, database: Describing).ConfigureAwait(false);
                if (secondProvider)
                {
                    Diagnostic conflict = split.AllDiagnostics.Single(d => d.Message.Contains("opens both", StringComparison.Ordinal));
                    Check.Contains("\"postgresql\" and \"sqlite\"", conflict.Message);
                    Check.Equal("the other provider opens here", conflict.Related.Single().Label);
                }
                else
                {
                    Check.True(!split.HasErrors, DiagnosticText.Format(split.AllDiagnostics));
                    Check.Equal("select id from item", split.Files["store"].CheckedTexts.Single().Written);
                }
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Refused(string label, string source, LibrarySettings? settings, DiagnosticCodeInfo code, string? underlined, string message)
    {
        CheckedFile file = CheckWith(source, settings);
        Check.True(
            file.AllDiagnostics.Count() == 1 && file.AllDiagnostics.First().Code == code.Code,
            $"{label}: expected exactly one {code.Code} but got:\n" + DiagnosticText.Format(file.AllDiagnostics));
        Diagnostic found = file.AllDiagnostics.First();
        if (underlined is not null)
        {
            Check.Equal(underlined, Underlined(found), label + ": the place");
        }

        Check.Contains(message, found.Message);
    }

    private sealed class Problems
    {
        private readonly List<string> _found = [];

        public void Try(Action check)
        {
            try
            {
                check();
            }
            catch (CheckFailedException failure)
            {
                _found.Add(failure.Message);
            }
        }

        public void Report()
        {
            if (_found.Count > 0)
            {
                Check.Fail(string.Join("\n", _found));
            }
        }
    }
}
