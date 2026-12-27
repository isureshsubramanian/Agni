using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.DatabaseGroup;

internal static class DatabaseApprovalTests
{
    private const string Find = "select id, name from item where name = $1";
    private const string Save = "update item set name = $1 where id = $2";

    private sealed record Use(string Function, string Command, bool Changes = false);

    private sealed record Source(string Name, params Use[] Uses)
    {
        public string? Program { get; init; }
    }

    private const string Shop = """
        record Item { id: Int }

        async fn find(db: Database) -> Result<List<Item>, DbError> {
            return await db.read(sql"select id from item where id > $1", 5, most: 10)
        }

        async fn save(db: Database) -> Result<Int, DbError> {
            await transaction db {
                let _ = await db.change(sql"update item set id = 1 where id = $1", 2, most: 1)?
            }?
            return Ok(1)
        }

        async fn start() {
            match await open_database() {
                Ok(db) => print("{await find(db)}")
                Err(problem) => print("{problem}")
            }
        }

        """;

    private static readonly string SplitShop = "use package \"Agni.Sqlite\"\n" + TransactionKit.Sql
        + Shop.Replace("open_database()", "sqlite.open()", StringComparison.Ordinal)
            .Replace("await transaction ", "await sql.transaction ", StringComparison.Ordinal)
            .Replace("db: Database", "db: sql.Database", StringComparison.Ordinal)
            .Replace("DbError", "sql.DbError", StringComparison.Ordinal);

    private static readonly Source ApprovedShop = new("app.agni",
        new Use("find", "select id from item where id > $1"),
        new Use("save", "update item set id = 1 where id = $1", Changes: true));

    private static readonly (string Label, Source[] Approved, Source[] Now, string[] Expected)[] Builds =
    [
        ("a command without any approval file", [], [new("app.agni", new Use("find", Find))],
            ["reads data and is used by find. Ask a person to read it and then run <approve app.agni>. The command: " + Find]),
        ("an approved command", [new("app.agni", new Use("find", Find))], [new("app.agni", new Use("find", Find))], []),
        ("a changed command", [new("app.agni", new Use("find", Find))], [new("app.agni", new Use("find", Find + " or 1 = 1"))],
            ["The command: " + Find + " or 1 = 1"]),
        ("only the spacing changed", [new("app.agni", new Use("find", Find))], [new("app.agni", new Use("find", Find + " "))], ["used by find"]),
        ("the same text now used for a change", [new("app.agni", new Use("save", Save))], [new("app.agni", new Use("save", Save, true))],
            ["It changes data and is used by save."]),
        ("an approved command in another function", [new("app.agni", new Use("find", Find))], [new("app.agni", new Use("other", Find))], []),
        ("an approved command in a new file", [new("app.agni", new Use("find", Find))], [new("app.agni"), new("store.agni", new Use("find", Find))], []),
        ("only the file it moved to is tested", [new("app.agni", new Use("find", Find))], [new("store.agni", new Use("find", Find))], []),
        ("a removed command", [new("app.agni", new Use("find", Find), new Use("save", Save, true))], [new("app.agni", new Use("find", Find))], []),
        ("one command used twice in a file", [], [new("app.agni", new Use("find", Find), new Use("again", Find))], ["used by find, again."]),
        ("one command used in two files", [], [new("app.agni", new Use("find", Find)), new("store.agni", new Use("look", Find))], ["used by find, look."]),
        ("two new commands", [], [new("app.agni", new Use("find", Find), new Use("save", Save, true))], ["reads data", "changes data"]),
        ("hidden characters are shown", [], [new("app.agni", new Use("find", "select 1\n\u001b[2K\u202E\u200B"))], ["The command: select 1\\n\\u{1B}[2K\\u{202E}\\u{200B}"]),
        ("a file without commands", [], [new("app.agni")], []),
        ("a command that runs its text value", [], [new("app.agni", new Use("search", "select cast(query_to_xml($1, true, false, '') as text) as x"))],
            ["Caution: it uses query_to_xml, which runs its text value as a query"]),
        ("a real program without any approval file", [], [new("app.agni") { Program = SplitShop }], ["is used by find.", "is used by save."]),
        ("only the program changed, to the new form", [ApprovedShop], [new("app.agni") { Program = Shop }], []),
        ("the new form and a changed command", [ApprovedShop],
            [new("app.agni") { Program = SplitShop.Replace("id > $1", "id >= $1", StringComparison.Ordinal) }],
            ["reads data and is used by find. Ask a person to read it and then run <approve app.agni>. The command: select id from item where id >= $1"]),
    ];

    [Test(Smoke = true)]
    private static async Task Build_run_and_test_need_an_approval_for_each_new_or_changed_command(CancellationToken cancellationToken)
    {
        foreach ((string label, Source[] approved, Source[] now, string[] expected) in Builds)
        {
            string folder = Repo.NewTempFolder("database-approval");
            foreach (Source source in approved)
            {
                CheckedFile before = File(folder, source);
                await ApproveAsync(before, SheetBuilder.Build(before.Tree, checkedFile: before), cancellationToken).ConfigureAwait(false);
            }

            IReadOnlyList<Diagnostic> found = await CheckAsync(folder, now, cancellationToken).ConfigureAwait(false);
            Check.Equal(expected.Length, found.Count, label + ": " + DiagnosticText.Format(found));
            foreach ((Diagnostic diagnostic, string words) in found.Zip(expected))
            {
                Check.Equal("AGNI3755", diagnostic.Code, label);
                Check.Contains(words, diagnostic.Message);
            }

            if (now is [{ Program: var changed }] && changed == Shop)
            {
                CheckedFile before = File(folder, approved.Single());
                CheckedFile after = File(folder, now.Single());
                using JsonDocument oldApproval = JsonDocument.Parse(Json(SheetBuilder.Build(before.Tree, checkedFile: before), forBaseline: true));
                using JsonDocument newApproval = JsonDocument.Parse(Json(SheetBuilder.Build(after.Tree, checkedFile: after), forBaseline: true));
                Check.Equal(oldApproval.RootElement.GetProperty("databaseCommands").GetRawText(),
                    newApproval.RootElement.GetProperty("databaseCommands").GetRawText(), label);
                CheckedCommand[] original = Commands(File(folder, new Source("app.agni") { Program = SplitShop }));
                CheckedCommand[] moved = Commands(after);
                Check.Equal(original.Length, moved.Length, label);
                foreach ((CheckedCommand oldCommand, CheckedCommand newCommand) in original.Zip(moved))
                {
                    Check.Equal(oldCommand.Written, newCommand.Written, label);
                    Check.Equal(oldCommand.Sent, newCommand.Sent, label);
                    Check.Equal(Fingerprint(oldCommand.Sent), Fingerprint(newCommand.Sent), label);
                }
            }

            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task Approval_shows_each_command_and_keeps_one_that_moved(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("database-approval");
        CheckedFile file = File(folder, new Source("app.agni", new Use("find", Find), new Use("again", Find), new Use("save", Save, true)));
        ContractSheet sheet = SheetBuilder.Build(file.Tree, checkedFile: file);
        string text = SheetOutput.Text(sheet);
        Check.Contains(", 2 database commands.\n", text);
        Check.Contains($"\nDatabase commands:\n   {Find}\n     This command reads data, used by find, again.\n   {Save}\n     This command changes data, used by save.\n", text);
        Check.Contains($"\"databaseCommands\":[{{\"use\":\"read\",\"command\":\"{Find}\"}},{{\"use\":\"change\",\"command\":\"{Save}\"}}]", Json(sheet, forBaseline: true));
        Check.Contains("\"functions\":[\"find\",\"again\"]", Json(sheet, forBaseline: false));
        Check.SameItems(
            [$"added database command that reads data, used by find, again: {Find}", $"added database command that changes data, used by save: {Save}"],
            [.. BaselineChanges.Describe(sheet, null)], "the first approval lists every command");

        Baseline old = Read(Json(sheet, forBaseline: true));
        Check.Equal(0, BaselineChanges.Describe(sheet, old).Count, "nothing changed");
        CheckedFile empty = File(folder, new Source("app.agni"));
        string store = Path.Combine(folder, "store.agni");
        await System.IO.File.WriteAllTextAsync(store, $"moved {Find}", cancellationToken).ConfigureAwait(false);
        ContractSheet kept = await LibraryTextApprovals.KeepUsedElsewhereAsync(SheetBuilder.Build(empty.Tree, checkedFile: empty), old, empty.Tree.File.Path, cancellationToken).ConfigureAwait(false);
        Check.SameItems([$"removed database command that changes data: {Save}"], [.. BaselineChanges.Describe(kept, old)], "only the command nobody uses is dropped");
        await ApproveAsync(empty, kept, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, (await CheckAsync(folder, [new("app.agni"), new("store.agni", new Use("find", Find))], cancellationToken).ConfigureAwait(false)).Count, "the moved command stays approved");
        Check.Equal(1, (await CheckAsync(folder, [new("app.agni", new Use("save", Save, true))], cancellationToken).ConfigureAwait(false)).Count, "a dropped command needs approval again");
        Directory.Delete(folder, recursive: true);
    }

    [Test]
    private static async Task The_approval_file_stays_the_same_without_commands_and_refuses_damaged_ones(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("database-approval");
        CheckedFile plain = File(folder, new Source("app.agni"));
        ContractSheet withoutChecker = SheetBuilder.Build(plain.Tree);
        ContractSheet sheet = SheetBuilder.Build(plain.Tree, checkedFile: plain);
        string before = Json(sheet, forBaseline: true);
        Check.True(!before.Contains("database", StringComparison.OrdinalIgnoreCase), "the approval file has no new field");
        Check.True(!Json(sheet, forBaseline: false).Contains("database", StringComparison.OrdinalIgnoreCase), "the listed JSON has no new field");
        Check.Equal(SheetOutput.Text(withoutChecker), SheetOutput.Text(sheet), "the listed sheet");
        Check.Equal(0, Read(before).LibraryTexts.Count, "an old approval file reads and approves no command");

        (string List, string Problem)[] damaged =
        [
            ("{}", "is not a list"),
            ("[{\"use\":\"read\"}]", "has no \"command\""),
            ("[{\"use\":\"any\",\"command\":\"select 1\"}]", "has no \"command\""),
            ("[1]", "has no \"command\""),
            ("[{\"use\":\"read\",\"command\":\"select 1\"},{\"use\":\"read\",\"command\":\"select 1\"}]", "listed twice"),
        ];
        foreach ((string list, string problem) in damaged)
        {
            string json = before[..^1] + ",\"databaseCommands\":" + list + "}";
            Check.Contains(problem, string.Join("; ", Baseline.Read(json).Problems));
            await System.IO.File.WriteAllTextAsync(Path.Combine(folder, "app.baseline.json"), json, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<Diagnostic> found = await CheckAsync(folder, [new("app.agni", new Use("find", "select 1"))], cancellationToken).ConfigureAwait(false);
            Check.Equal("AGNI3046", string.Join(", ", found.Select(static d => d.Code)), "a damaged file approves nothing: " + list);
        }

        Directory.Delete(folder, recursive: true);
    }

    private static CheckedCommand[] Commands(CheckedFile file) =>
        [.. file.HandleCalls.Values.Select(static call => call.Command).OfType<CheckedCommand>().OrderBy(static command => command.Written, StringComparer.Ordinal)];

    private static string Fingerprint(string command) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(command)));

    private static Task<IReadOnlyList<Diagnostic>> CheckAsync(string folder, Source[] sources, CancellationToken cancellationToken) =>
        LibraryTextApprovals.CheckAsync([.. sources.Select(source => File(folder, source))], static path => $"<approve {Path.GetFileName(path)}>", cancellationToken);

    private static CheckedFile File(string folder, Source source)
    {
        if (source.Program is { } program)
        {
            string path = Path.Combine(folder, source.Name);
            CheckedFile whole = Checker.Check(Parser.Parse(new SourceFile(path, program)), null, TransactionKit.MayChange);
            if (program == Shop)
            {
                Check.True(whole.HasErrors, "the old form is refused");
                FixResult migrated = FixApplier.Apply(whole.Tree.File,
                    whole.AllDiagnostics.Where(static diagnostic => diagnostic.Code == DiagnosticCodes.OldDatabaseSyntax.Code));
                Check.True(migrated.Succeeded && migrated.AppliedFixes > 0, "the old source has applicable fixes");
                whole = Checker.Check(Parser.Parse(new SourceFile(path, migrated.Text)), null, TransactionKit.MayChange);
            }

            Check.True(!whole.HasErrors, DiagnosticText.Format(whole.AllDiagnostics));
            return whole;
        }

        var text = new StringBuilder("fn nothing() {\n}\n");
        var commands = new List<CheckedTextUse>();
        foreach (Use use in source.Uses)
        {
            text.Append("\nfn ").Append(use.Function).Append("() {\n    ");
            commands.Add(new CheckedTextUse(use.Command, use.Changes, new TextSpan(text.Length, 5), [], null));
            text.Append("print(\"run\")\n}\n");
        }

        CheckedFile file = Checker.Check(Parser.Parse(new SourceFile(Path.Combine(folder, source.Name), text.ToString())));
        Check.True(!file.HasErrors, DiagnosticText.Format(file.AllDiagnostics));
        typeof(CheckedFile).GetProperty(nameof(CheckedFile.CheckedTexts))!.SetValue(file, commands);
        return file;
    }

    private static Task ApproveAsync(CheckedFile file, ContractSheet sheet, CancellationToken cancellationToken) =>
        System.IO.File.WriteAllTextAsync(Baseline.PathFor(file.Tree.File.Path), Json(sheet, forBaseline: true), cancellationToken);

    private static string Json(ContractSheet sheet, bool forBaseline)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            SheetOutput.Write(writer, sheet, forBaseline);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static Baseline Read(string json)
    {
        (Baseline? baseline, IReadOnlyList<string> problems) = Baseline.Read(json);
        Check.True(baseline is not null, string.Join("; ", problems));
        return baseline!;
    }
}
