using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.DatabaseGroup.TransactionKit;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.DatabaseGroup;

internal static class TransactionTests
{
    private const string Change = "await db.change(sql\"update a set v = 1 where v = 2\", most: 1)?";
    private const string Pair = "record Pair { v: Int }\n";
    private const string Lines = "record Line { number: Int, line: Text }\n";
    private const string Other = "async fn other() -> Int { return 1 }\n";

    [Test]
    private static async Task Transaction_parses_and_formats(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string Formatted, int Blocks)[] rows =
        [
            ("a block over several lines",
                "async fn work() {\n    await sql.transaction db {\n        save()\n    }?\n}\n",
                "async fn work() {\n    await sql.transaction db {\n        save()\n    }?\n}\n", 1),
            ("spaces and indentation are put right",
                "async fn work() {\n    await sql.transaction   db{\n    save()\n  }?\n}\n",
                "async fn work() {\n    await sql.transaction db {\n        save()\n    }?\n}\n", 1),
            ("the result kept in a name",
                "async fn work() {\n    let saved = await sql.transaction db {\n        save()\n    }\n}\n",
                "async fn work() {\n    let saved = await sql.transaction db {\n        save()\n    }\n}\n", 1),
            ("transaction is an ordinary name elsewhere",
                "fn work(transaction: Int) -> Int {\n    if transaction > 1 {\n        return transaction\n    }\n    transaction + 1\n}\n",
                "fn work(transaction: Int) -> Int {\n    if transaction > 1 {\n        return transaction\n    }\n    transaction + 1\n}\n", 0),
            ("a condition and a function named transaction",
                "fn work(ready: Bool) {\n    let transaction = ready\n    if transaction {\n        print(transaction)\n    }\n    transaction(1)\n}\n",
                "fn work(ready: Bool) {\n    let transaction = ready\n    if transaction {\n        print(transaction)\n    }\n    transaction(1)\n}\n", 0),
        ];
        AllRows(
            rows.Select(row => (row.Label, (Action)(() =>
            {
                SyntaxTree tree = Parser.Parse(new SourceFile("transaction.agni", row.Source));
                Check.True(tree.Diagnostics.Count == 0, "no diagnostics: " + DiagnosticText.Format(tree.Diagnostics));
                Check.Equal(row.Source, tree.Rebuild(), "the tree keeps every character");
                SyntaxNode[] found = [.. tree.Root.DescendantNodesAndSelf().Where(node => node.Kind == SyntaxKind.LibraryBlockExpression)];
                Check.Equal(row.Blocks, found.Length, "transactions");
                foreach (SyntaxNode node in found)
                {
                    Check.Equal("db", tree.TextOf(new LibraryBlockSyntax(node).Handle), "database");
                }

                FormatResult formatted = Formatter.FormatText(row.Source);
                Check.True(formatted.IsFormatted, "formatted: " + formatted.Reason);
                Check.Equal(row.Formatted, formatted.Text, "formatted text");
                Check.Equal(row.Formatted, Formatter.FormatText(row.Formatted).Text, "formatting twice changes nothing");
            }))),
            cancellationToken);
    }

    [Test]
    private static async Task Transaction_rules_are_checked(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Text, LibrarySettings? Settings, DiagnosticCodeInfo? Code, string Says)[] rows =
        [
            ("provider only", "use package \"Agni.Sqlite\"\nasync fn main() { let opened = await sqlite.open() }", MayChange, null, ""),
            ("provider missing", "async fn main() { let opened = await sqlite.open() }", MayChange, DiagnosticCodes.UnknownName, "use package \"Agni.Sqlite\""),
            ("SQL type missing", "fn walk(db: sql.Database) {}", MayChange, DiagnosticCodes.UnknownType, "use package \"Agni.Sql\""),
            ("checked text missing its import", "fn f() { let x = sql\"select 1\" }", MayChange, DiagnosticCodes.SqlCommandMisplaced, "use package \"Agni.Sql\""),
            ("wrong provider", "use package \"Agni.Postgres\"\nasync fn main() { let opened = await postgres.open() }", MayChange, DiagnosticCodes.ProjectDatabaseKindInvalid, "which differs from the project setting."),
            ("changes and an outside var", Work("await sql.transaction db {", "    total = " + Change, "}?"), MayChange, null, ""),
            ("change_many is an ordinary call", Work("await sql.transaction db {", "    total = await db.change_many(sql\"insert into a (v) values ($1)\", [Pair(v: 1), Pair(v: 2)], most: 2)?", "}?") + Pair, MayChange, null, ""),
            ("a loop of its own may be left", Work("await sql.transaction db {", "    for i in 1..3 {", "        if i == 2 { break }", "        total = " + Change, "    }", "}?"), MayChange, null, ""),
            ("for_user before the block", Work("let mine = db.for_user(\"ann\")", "await sql.transaction mine {", "    total = await mine.change(sql\"update a set v = 1 where v = 2\", most: 1)?", "}?"), MayChange, null, ""),
            ("the result handled with match", Work("match await sql.transaction db {", "    total = " + Change, "} {", "    Ok() => print(\"saved\")", "    Err(e) => print(e.message)", "}"), MayChange, null, ""),
            ("two blocks after each other", Work("await sql.transaction db {", "    total = " + Change, "}?", "await sql.transaction db {", "    total = " + Change, "}?"), MayChange, null, ""),
            ("not a database", Work("let n = 1", "await sql.transaction n {", "    print(\"x\")", "}?"), MayChange, DiagnosticCodes.TransactionNeedsDatabase, "'n' is an Int"),
            ("without await", Work("let r = sql.transaction db {", "    total = " + Change, "}"), MayChange, DiagnosticCodes.TransactionWithoutAwait, "await sql.transaction db"),
            ("changes are not allowed", Work("await sql.transaction db {", "    print(\"x\")", "}?"), MayOnlyRead, DiagnosticCodes.TransactionNeedsChanges, "changes = true"),
            ("no database settings", Work("await sql.transaction db {", "    print(\"x\")", "}?"), null, DiagnosticCodes.TransactionNeedsChanges, "agni.toml"),
            ("a block inside a block", Work("await sql.transaction db {", "    await sql.transaction db {", "        total = " + Change, "    }?", "}?"), MayChange, DiagnosticCodes.TransactionInsideTransaction, "inside another"),
            ("return", Work("await sql.transaction db {", "    if total == 0 {", "        return Ok(1)", "    }", "    total = " + Change, "}?"), MayChange, DiagnosticCodes.LeavingTransaction, "'return'"),
            ("break of the loop around", Work("for i in 1..3 {", "    await sql.transaction db {", "        if i == 2 { break }", "        total = " + Change, "    }?", "}"), MayChange, DiagnosticCodes.LeavingTransaction, "'break'"),
            ("continue of the loop around", Work("for i in 1..3 {", "    await sql.transaction db {", "        if i == 2 { continue }", "        total = " + Change, "    }?", "}"), MayChange, DiagnosticCodes.LeavingTransaction, "'continue'"),
            ("waiting for an own function", Work("await sql.transaction db {", "    total = await other()", "}?") + Other, MayChange, DiagnosticCodes.TransactionWait, "its own database 'db'"),
            ("waiting for parallel work", Work("await sql.transaction db {", "    let (a, b) = await parallel { other(), other() }", "    total = a + b", "}?") + Other, MayChange, DiagnosticCodes.TransactionWait, "its own database 'db'"),
            ("another database", Work("let again = db.for_user(\"ann\")", "await sql.transaction db {", "    total = await again.change(sql\"update a set v = 1 where v = 2\", most: 1)?", "}?"), MayChange, DiagnosticCodes.TransactionWait, "its own database 'db'"),
            ("for_user inside", Work("await sql.transaction db {", "    let mine = db.for_user(\"ann\")", "}?"), MayChange, DiagnosticCodes.TransactionDatabaseView, "let mine = db.for_user(\"ann\")"),
            ("with_limit inside", Work("await sql.transaction db {", "    let mine = db.with_limit(5)", "}?"), MayChange, DiagnosticCodes.TransactionDatabaseView, "transaction mine { ... }"),
            ("another failure type", Work("await sql.transaction db {", "    total = name()?", "}?") + "fn name() -> Result<Int, Text> { return Err(\"x\") }\n", MayChange, DiagnosticCodes.TransactionFailureType, "fails with Text"),
            ("an absent value", Work("await sql.transaction db {", "    total = name()?", "}?") + "fn name() -> Int? { return None }\n", MayChange, DiagnosticCodes.TransactionFailureType, "absent value"),
            ("changing the database itself", TransactionKit.Sql + "async fn work(first: sql.Database) -> Result<Nothing, sql.DbError> {\n    var db = first\n    await sql.transaction db {\n        db = first\n    }?\n    return Ok()\n}\n", MayChange, DiagnosticCodes.CannotChange, "block's own database"),
            ("the library form without await", Work("let r = sql.transaction db {", "    total = " + Change, "}"), MayChange, DiagnosticCodes.TransactionWithoutAwait, "await sql.transaction db"),
            ("the library form names its own block", Work("await sql.transaction db {", "    let mine = db.for_user(\"ann\")", "}?"), MayChange, DiagnosticCodes.TransactionDatabaseView, "'sql.transaction mine { ... }'"),
            ("the library form, made by hand", Work("let x = 1") + "fn f() {\n    let d = sql.Database()\n}\n", MayChange, DiagnosticCodes.DatabaseUsedAsValue, "Open it with 'await sqlite.open()'"),
            ("another library with rows, a text, many values and a block", Draft("var mine = d.with_room(10)", "let all: List<Line> = await mine.lines(most: 5)?", "let one: Line? = await d.line_at(1)?", "let some: List<Line> = await d.find(draft\"starts with $1\", \"a\", most: 5)?", "await drafts.together d {", "    total = await d.add_many([Pair(line: \"x\")])?", "}?", "print(\"{all}{one}{some}\")") + "record Pair { line: Text }\n" + Lines, null, null, ""),
            ("another library, without await", Draft("let r = drafts.together d {", "    total = await d.count()?", "}"), null, DiagnosticCodes.TransactionWithoutAwait, "waits for the draft, so it is written with 'await' in front: 'await drafts.together d"),
            ("another library, return in its block", Draft("await drafts.together d {", "    return Ok(1)", "}?"), null, DiagnosticCodes.LeavingTransaction, "a 'drafts.together' block"),
            ("another library, another handle in its block", Draft("let room = d.with_room(5)", "await drafts.together d {", "    total = await room.count()?", "}?"), null, DiagnosticCodes.TransactionWait, "its own draft 'd'"),
            ("another library, a new handle in its block", Draft("await drafts.together d {", "    let room = d.with_room(5)", "}?"), null, DiagnosticCodes.TransactionDatabaseView, "'let mine = d.with_room(10)', and then write 'drafts.together mine { ... }'"),
            ("another library, not its handle", Draft("await drafts.together total {", "    print(\"x\")", "}?"), null, DiagnosticCodes.TransactionNeedsDatabase, "needs a Draft, but 'total' is an Int. Use the draft that 'drafts.open' gave."),
            ("another library, compared", Draft("print(\"{d == d}\")"), null, DiagnosticCodes.DatabaseUsedAsValue, "A Draft cannot be compared."),
            ("another library, kept in a list", Draft("let ds = [d]"), null, DiagnosticCodes.DatabaseMisplaced, "A Draft can only be"),
            ("another library, a value out of its range", Draft("let room = d.with_room(101)"), null, DiagnosticCodes.DatabaseLimitWrong, "at most 100 lines"),
            ("another library, no most", Draft("let all: List<Line> = await d.lines()?") + Lines, null, DiagnosticCodes.DatabaseMostWrong, "'lines(..., most: 100)'"),
            ("another library, an unknown row type", Draft("let all = await d.lines(most: 1)?"), null, DiagnosticCodes.DatabaseRowTypeUnknown, "await d.lines(...)?"),
            ("another library, an ordinary text", Draft("let all: List<Line> = await d.find(\"starts with a\", most: 1)?") + Lines, null, DiagnosticCodes.DatabaseCommandNotSql, "A draft command is not an ordinary text. Write draft in front of the quote"),
            ("another library, a text of the database", "use package \"Agni.Sql\"\n" + Draft("let all: List<Line> = await d.find(sql\"select 1\", most: 1)?") + Lines, null, DiagnosticCodes.SqlCommandMisplaced, "does not take sql"),
            ("another library, a text it refuses", Draft("let all: List<Line> = await d.find(draft\"has $1\", \"a\", most: 1)?") + Lines, null, DiagnosticCodes.SqlCommandRefused, "Write starts with $1"),
            ("another library, a value missing", Draft("let all: List<Line> = await d.find(draft\"starts with $1\", most: 1)?") + Lines, null, DiagnosticCodes.DatabaseValueCount, "needs 1 value"),
            ("another library, read in a loop", Draft("for i in 1..3 {", "    let one: Line? = await d.line_at(i)?", "    print(\"{one}\")", "}") + Lines, null, DiagnosticCodes.DatabaseReadInLoop, "This reads from the draft again"),
            ("in a function that cannot wait", TransactionKit.Sql + "fn work(db: sql.Database) -> Result<Nothing, sql.DbError> {\n    return await sql.transaction db {\n        print(\"x\")\n    }\n}\n", MayChange, DiagnosticCodes.AwaitOutsideAsync, "async fn work"),
        ];
        const string Old = "async fn work(db: Database) -> Result<Nothing, DbError> {\n    await transaction db { print(\"x\") }?\n    return Ok()\n}\n";
        const string Former = "use package \"Agni.Database\"\nasync fn work(db: database.Database) -> Result<Nothing, database.DbError> {\n    await database.transaction db { print(\"x\") }?\n    return Ok()\n}\n";
        const string Open = "async fn connect() { let found = await open_database() }\n";
        (string Source, LibrarySettings? Settings, string[] Words, string? Provider, string? Blocked)[] migrations =
        [
            (Old, MayChange, ["Database", "DbError", "transaction"], null, null),
            (Former + Open.Replace("open_database", "database.open", StringComparison.Ordinal), MayChange,
                ["use package \"Agni.Database\"", "database.Database", "database.DbError", "database.transaction", "database.open"], "Agni.Sqlite", null),
            ("// opening\r\nuse package \"Agni.Sql\"\r\n" + Open.ReplaceLineEndings("\r\n"), MayChange, ["open_database"], "Agni.Sqlite", null),
            ("// Opens the shop.\npub " + Open, MayChange, ["open_database"], "Agni.Sqlite", null),
            ("// The shop.\n\n// Opens it.\n// It may fail.\n" + Open, MayChange, ["open_database"], "Agni.Sqlite", null),
            ("refines slow\n\n// Opens the shop.\n" + Open, MayChange, ["open_database"], "Agni.Sqlite", null),
            (Open, Database.DatabaseCallKit.Settings, ["open_database"], "Agni.Postgres", null),
            (Open, Database.DatabaseCallKit.SettingsFor(Agni.Sql.Checks.DatabaseEngine.SqlServer), ["open_database"], "Agni.SqlServer", null),
            (Open, null, ["open_database"], null, "Set kind under [database]"),
            (Open + "fn sqlite() { print(\"x\") }\n", MayChange, ["open_database"], null, "already uses 'sqlite'"),
            (Old.Replace("work(db:", "work(sql: Int, db:", StringComparison.Ordinal), MayChange,
                ["Database", "DbError", "transaction"], null, "already uses 'sql'"),
        ];
        foreach (var row in migrations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckedFile old = CheckWith(row.Source, row.Settings);
            Diagnostic[] errors = [.. old.AllDiagnostics.Where(static d => d.Code == DiagnosticCodes.OldDatabaseSyntax.Code)];
            Check.True(old.HasErrors, "the old program is refused");
            Check.SameItems(row.Words, errors.Select(d => row.Source.Substring(d.Location.Span.Start, d.Location.Span.Length)));
            if (row.Blocked is { } problem)
            {
                foreach (Diagnostic error in errors)
                {
                    Check.Contains(problem, error.Message);
                    Check.Equal(0, error.Fixes.Count);
                }

                continue;
            }

            Check.True(errors.All(static error => error.Fixes is [{ IsMachineSafe: true }]), "each error offers one migration");
            FixResult fixedFile = FixApplier.Apply(old.Tree.File, old.AllDiagnostics);
            Check.True(fixedFile.Succeeded, string.Join(", ", fixedFile.Problems));
            if (row.Source.Contains("Opens ", StringComparison.Ordinal))
            {
                string kept = fixedFile.Text.Replace("use package \"Agni.Sql\"\nuse package \"Agni.Sqlite\"\n\n", string.Empty, StringComparison.Ordinal);
                Check.Equal(row.Source.Replace("open_database", "sqlite.open", StringComparison.Ordinal), kept, "the imports stand apart from comments and other items");
                if (row.Source.StartsWith("refines", StringComparison.Ordinal))
                {
                    Check.True(fixedFile.Text.StartsWith("refines slow\n\nuse package", StringComparison.Ordinal), fixedFile.Text);
                    continue;
                }
            }

            CheckedFile converted = CheckWith(fixedFile.Text, row.Settings);
            Accepted(converted);
            CoreProgram lowered = CoreLowering.Lower(converted);
            using Database.DatabaseCallKit emitted = await Database.DatabaseCallKit.CompileAsync("migration", lowered, cancellationToken).ConfigureAwait(false);
            Check.True(File.Exists(emitted.ProgramPath), "the migrated program emits an assembly");
            Check.Equal(1, PackageUses.CollectWritten(converted.Tree).Count(static use => use.Name == "Agni.Sql"));
            if (row.Provider is { } provider)
            {
                Check.Equal(1, PackageUses.CollectWritten(converted.Tree).Count(use => use.Name == provider));
            }
        }

        const string OwnNames = """
            record Database { count: Int }
            record DbError { message: Text }
            fn open_database() -> Database { return Database(count: 2) }
            fn transaction() -> DbError { return DbError(message: "none") }
            fn main() { print("{open_database().count} {transaction().message}") }
            """;
        CheckedFile ordinary = CheckWith(OwnNames, null);
        Accepted(ordinary);
        CheckedFile taken = CheckWith(TransactionKit.Sql + OwnNames, MayChange);
        Check.SameItems([DiagnosticCodes.TypeDeclaredTwice.Code], taken.AllDiagnostics.Select(static diagnostic => diagnostic.Code), "one name for two error types");
        CheckedFile mixed = CheckWith(TransactionKit.Sql + OwnNames.Replace("DbError", "Failure", StringComparison.Ordinal) + "\n" + """

            async fn connect(db: sql.Database) -> Result<Nothing, sql.DbError> {
                await sql.transaction db { print("x") }?
                return Ok()
            }
            """, MayChange);
        Accepted(mixed);
        using Database.DatabaseCallKit mixedAssembly = await Database.DatabaseCallKit.CompileAsync("mixed", CoreLowering.Lower(mixed), cancellationToken).ConfigureAwait(false);
        Check.True(File.Exists(mixedAssembly.ProgramPath), "user and library types can coexist");

        AllRows(
            rows.Select(row => (row.Label, (Action)(() =>
            {
                CheckedFile file = CheckWith(row.Text, row.Settings);
                if (row.Code is null)
                {
                    Accepted(file);
                    if (row.Label == "provider only")
                    {
                        HandleCall opening = file.HandleCalls.Values.Single();
                        Check.Equal("Agni.Sqlite", opening.OpeningPackage);
                        Check.Equal(HandleLibrary.Find("Agni.Sql")!.Handle, opening.Library.Handle);
                        Check.Equal(HandleLibrary.Find("Agni.Sql")!.Error, opening.Library.Error);
                        Check.SameItems(["Agni.Sql", "Agni.Sqlite"], CoreLowering.Lower(file).HandleLibraries);
                    }
                    return;
                }

                Diagnostic problem = Only(file, row.Code);
                Check.Contains(row.Says, problem.Message);
                if (row.Label is "provider missing" or "SQL type missing" or "checked text missing its import")
                {
                    Check.Equal(row.Says + "\n", problem.Fixes.Single().Edits.Single().Replacement);
                }
                if (row.Code == DiagnosticCodes.TransactionWithoutAwait)
                {
                    Accepted(CheckWith(ApplySafeFixes(file).Replace("    return Ok(total)", "    r?\n    return Ok(total)", StringComparison.Ordinal), row.Settings));
                }
            }))),
            cancellationToken);
    }

    [Test]
    private static async Task Transaction_saves_everything_or_nothing(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string two = Work("await sql.transaction db {", "    total = await db.change(sql\"update a set v = 1 where v = 2\", most: 1)?", "    total = total + await db.change(sql\"update b set v = 1 where v = 2\", most: 1)?", "}?");
        string kept = Work("let r = await sql.transaction db {", "    total = await db.change(sql\"update a set v = 1 where v = 2\", most: 1)?", "    total = total + await db.change(sql\"update b set v = 1 where v = 2\", most: 1)?", "}", "match r {", "    Ok() => print_nothing()", "    Err(_) => { total = total + 10 }", "}")
            + "fn print_nothing() { }\n";
        string loops = Work("await sql.transaction db {", "    for i in 1..3 {", "        for j in 1..3 {", "            total = total + await db.change(sql\"update a set v = 1 where v = 2\", most: 1)?", "            if j == 2 { total = total + await db.change(sql\"update b set v = 1 where v = 2\", most: 1)? }", "        }", "    }", "}?");
        string stops = Work("await sql.transaction db {", "    total = await db.change(sql\"update a set v = 1 where v = 2\", most: 1)?", "    assert total == 2", "    total = await db.change(sql\"update b set v = 1 where v = 2\", most: 1)?", "}?");
        string twice = Work("for i in 1..3 {", "    await sql.transaction db {", "        total = total + await db.change(sql\"update a set v = 1 where v = 2\", most: 1)?", "    }?", "}", "total = total + await db.change(sql\"update c set v = 1 where v = 2\", most: 1)?");
        (string Label, string Text, string[] Failures, string Expected)[] rows =
        [
            ("everything is saved at the end", two, [], "db.Begin; inside.a; inside.b; inside.Save; Ok(2)"),
            ("the first failure undoes and is given back", two, ["a"], "db.Begin; inside.a; inside.Undo; Err(a failed)"),
            ("a later failure undoes all", two, ["b"], "db.Begin; inside.a; inside.b; inside.Undo; Err(b failed)"),
            ("a failed undo keeps the first failure", two, ["b", "Undo"], "db.Begin; inside.a; inside.b; inside.Undo; Err(b failed)"),
            ("a failed begin runs nothing", two, ["Begin"], "db.Begin; Err(Begin failed)"),
            ("a failed save is the failure", two, ["Save"], "db.Begin; inside.a; inside.b; inside.Save; Err(Save failed)"),
            ("only the block is left", kept, ["b"], "db.Begin; inside.a; inside.b; inside.Undo; Ok(11)"),
            ("a failure leaves loops inside the block", loops, ["b"], "db.Begin; inside.a; inside.a; inside.b; inside.Undo; Err(b failed)"),
            ("a stop inside saves nothing", stops, [], "db.Begin; inside.a; stop: total == 2"),
            ("a block in a loop, then the outside database again", twice, [], "db.Begin; inside.a; inside.Save; db.Begin; inside.a; inside.Save; db.c; Ok(3)"),
        ];
        AllRows(
            rows.Select(row => (row.Label, (Action)(() =>
            {
                Check.Equal(row.Expected, Run(row.Text, row.Failures), "steps");
            }))),
            cancellationToken);
    }
}
