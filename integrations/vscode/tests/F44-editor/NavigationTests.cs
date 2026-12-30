using System.Text.Json.Nodes;
using Agni.TestRunner;

namespace Agni.Extension.Tests;

internal static class NavigationTests
{
    [Test]
    private static async Task Hover_and_definition_find_the_declaration(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync("shapes", cancellationToken).ConfigureAwait(false);
        string text = await editor.OpenAsync("main.agni", cancellationToken).ConfigureAwait(false);
        (string Marker, string Hover, string File, int Line)[] rows =
        [
            ("shapes.|make(", "Makes a box.", "shapes.agni", 19),
            ("made.|width}", "width: Side", "shapes.agni", 14),
            ("{|size(box", "fn size(", "main.agni", 9),
            ("{|width}", "width: Int", "main.agni", 17),
        ];
        foreach ((string marker, string hover, string file, int line) in rows)
        {
            JsonNode? shown = await editor.RequestAsync("textDocument/hover", editor.At("main.agni", text, marker), cancellationToken).ConfigureAwait(false);
            Check.Contains(hover, (string?)shown?["contents"]?["value"] ?? "nothing at " + marker);
            JsonNode? place = await editor.RequestAsync("textDocument/definition", editor.At("main.agni", text, marker), cancellationToken).ConfigureAwait(false);
            Check.Equal(editor.UriOf(file) + " " + line, (string?)place?["uri"] + " " + ((int?)place?["range"]?["start"]?["line"] + 1), marker);
        }

        await using EditorSession shop = await EditorSession.StartAsync("shop", cancellationToken).ConfigureAwait(false);
        string program = await shop.OpenAsync("main.agni", cancellationToken).ConfigureAwait(false);
        const string Redis = """
            use package "Agni.Redis"

            async fn go(store: redis.Redis, key: Text) -> Result<Nothing, redis.RedisError> {
                let opened = await redis.open()?
                let from_store = await store.get(key)?
                await store.set(key, "hello", seconds: 60)?
                let count = await store.add("counter", 1, seconds: 60)?
                return await store.remove(key)
            }
            """;
        await shop.OpenAsync("redis.agni", cancellationToken, Redis).ConfigureAwait(false);
        foreach ((string file, string source, string marker, string hover) in new[]
        {
            ("main.agni", program, "await |sqlite.open()", "use package \"Agni.Sqlite\""),
            ("main.agni", program, "sqlite.|open()", "async fn sqlite.open()"),
            ("main.agni", program, "sql.|transaction db", "await sql.transaction handle { ... }"),
            ("main.agni", program, "db: sql.|Database", "sql.Database"),
            ("main.agni", program, ", sql.|DbError>", "sql.DbError"),
            ("redis.agni", Redis, "Agni.|Redis", "Redis store"),
            ("redis.agni", Redis, "redis.|open()", "async fn redis.open()"),
            ("redis.agni", Redis, "store.|get(", "async fn get(key: Text)"),
            ("redis.agni", Redis, "store.|set(", "async fn set(key: Text, value: Text, seconds: Int)"),
            ("redis.agni", Redis, "store.|add(", "async fn add(key: Text, increment: Int, seconds: Int)"),
            ("redis.agni", Redis, "store.|remove(", "async fn remove(key: Text)"),
            ("redis.agni", Redis, "1, |seconds:", "seconds: Int"),
        })
        {
            JsonNode? shown = await shop.RequestAsync("textDocument/hover", shop.At(file, source, marker), cancellationToken).ConfigureAwait(false);
            Check.Contains(hover, (string?)shown?["contents"]?["value"] ?? "nothing at " + marker);
            Check.True(await shop.RequestAsync("textDocument/definition", shop.At(file, source, marker), cancellationToken).ConfigureAwait(false) is null, marker);
        }
    }

    [Test]
    private static async Task References_are_found_in_other_files(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync("doubles", cancellationToken).ConfigureAwait(false);
        string text = await editor.OpenAsync("a.agni", cancellationToken).ConfigureAwait(false);
        (string Marker, string Places)[] rows = [("|double(", "a.agni:2 b.agni:12"), ("|times: Int", "a.agni:2 a.agni:3 a.agni:4 a.agni:6 b.agni:12")];
        foreach ((string marker, string places) in rows)
        {
            JsonObject parameters = editor.At("a.agni", text, marker);
            parameters["context"] = new JsonObject { ["includeDeclaration"] = true };
            JsonNode? found = await editor.RequestAsync("textDocument/references", parameters, cancellationToken).ConfigureAwait(false);
            Check.Equal(places, string.Join(' ', found!.AsArray().Select(static place => Path.GetFileName(new Uri((string)place!["uri"]!).LocalPath)
                + ":" + ((int)place["range"]!["start"]!["line"]! + 1)).Order(StringComparer.Ordinal)), marker);
        }
    }

    [Test]
    private static async Task Suggestions_work_in_unfinished_text(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync(null, cancellationToken).ConfigureAwait(false);
        const string Before = "record Pair {\n    x: Int\n    y: Int\n}\n\nfn add(a: Int, b: Int) -> Int {\n    return a + b\n}\n\nfn go(p: Pair) {\n    ";
        const string After = "\n    let done = 1\n}\n";
        await editor.OpenAsync("main.agni", cancellationToken, Before + "let q = p.x" + After).ConfigureAwait(false);
        foreach (string line in new[] { "let q = p.|", "let q = add(p.|", "let q = add([p.|", "print(\"{p.|", "print(\"{p.|\")", "let q = add(p.|x, 2)" })
        {
            string text = Before + line.Replace("|", string.Empty, StringComparison.Ordinal) + After;
            await editor.ChangeAsync("main.agni", text, cancellationToken).ConfigureAwait(false);
            JsonNode? found = await editor.RequestAsync("textDocument/completion", editor.At("main.agni", text, line), cancellationToken).ConfigureAwait(false);
            Check.SameItems(["x", "y"], found!.AsArray().Select(static item => (string)item!["label"]!), line);
        }

        const string Suggest = "fn go() {\n    let calculate_total = 1\n    let clctot_sum = 2\n    ";
        foreach (string line in new[] { "let q = clctot|", "let q = \"clctot|\"", "let q = 1 // clctot|" })
        {
            string text = Suggest + line.Replace("|", string.Empty, StringComparison.Ordinal) + "\n    let clctot_hidden = 3\n}\n";
            await editor.ChangeAsync("main.agni", text, cancellationToken).ConfigureAwait(false);
            JsonNode? found = await editor.RequestAsync("textDocument/completion", editor.At("main.agni", text, line), cancellationToken).ConfigureAwait(false);
            string[] expected = line == "let q = clctot|" ? ["00:clctot_sum", "01:calculate_total"] : [];
            Check.SameItems(expected, found!.AsArray().Select(static item => (string?)item!["sortText"] + ":" + (string?)item["label"]), line);
        }

        foreach ((string line, string[] expected) in new (string, string[])[]
        {
            ("let calculate_total = clctot|", []),
            ("var calculate_total = clctot|", []),
            ("for (key, calculate_total) in [1: 2] { let q = clctot| }", ["calculate_total"]),
            ("for (key, calculate_total) in clctot| { print(key) }", []),
        })
        {
            string text = "fn go() {\n    " + line.Replace("|", string.Empty, StringComparison.Ordinal) + "\n}\n";
            await editor.ChangeAsync("main.agni", text, cancellationToken).ConfigureAwait(false);
            JsonNode? found = await editor.RequestAsync("textDocument/completion", editor.At("main.agni", text, line), cancellationToken).ConfigureAwait(false);
            Check.SameItems(expected, found!.AsArray().Select(static item => (string)item!["label"]!), line);
        }

        await using EditorSession shop = await EditorSession.StartAsync("shop", cancellationToken).ConfigureAwait(false);
        string program = await shop.OpenAsync("main.agni", cancellationToken).ConfigureAwait(false);
        program = program.Replace("    let order_id = 101\n", "    let order_id = 101\n    let more = await db.\n", StringComparison.Ordinal);
        await shop.ChangeAsync("main.agni", program, cancellationToken).ConfigureAwait(false);
        foreach ((string place, string[] expected) in new (string, string[])[]
        {
            ("let more = await db.|", ["read", "read_one", "change", "change_read", "change_many", "for_user", "with_limit"]),
            ("await sqlite.|open()", ["open"]),
            ("await sql.|transaction db", ["Database", "DbError", "transaction"]),
            ("db: sql.|Database", ["Database", "DbError", "transaction"]),
            ("sql\"sel|ect id", []),
        })
        {
            JsonNode? found = await shop.RequestAsync("textDocument/completion", shop.At("main.agni", program, place), cancellationToken).ConfigureAwait(false);
            Check.SameItems(expected, found!.AsArray().Select(static item => (string)item!["label"]!), place);
        }

        const string Drafts = "use package \"Agni.Drafts\"\n\nasync fn go(draft: drafts.Draft) {\n    ";
        const string DraftMember = "let n = await drafts.|";
        string untrusted = Drafts + DraftMember.Replace("|", string.Empty, StringComparison.Ordinal) + "\n}\n";
        await editor.ChangeAsync("main.agni", untrusted, cancellationToken).ConfigureAwait(false);
        JsonNode? rejected = await editor.RequestAsync("textDocument/completion", editor.At("main.agni", untrusted, DraftMember), cancellationToken).ConfigureAwait(false);
        Check.SameItems([], rejected!.AsArray(), "production server refuses the sample library");

        await using EditorSession samples = await EditorSession.StartAsync(null, cancellationToken, sampleLibrary: true).ConfigureAwait(false);
        await samples.OpenAsync("main.agni", cancellationToken, untrusted).ConfigureAwait(false);
        foreach ((string before, string line, string[] expected) in new (string, string, string[])[]
        {
            ("use package \"Agni.Redis\"\n\nasync fn go(store: redis.Redis) {\n    ", "let n = await redis.|", ["Redis", "RedisError", "open"]),
            ("use package \"Agni.Redis\"\n\nasync fn go(store: redis.Redis) {\n    ", "let n = await store.|", ["get", "set", "add", "remove"]),
            ("", "use package \"Agni.Re|\"", ["Agni.Redis"]),
            ("", "use package \"Agni.Re|", ["Agni.Redis"]),
            ("use package \"Agni.Redis\"\n\nasync fn go(store: redis.Redis) {\n    ", "let n = await store.set(\"key\", \"value\", se|)", ["seconds:"]),
            ("use package \"Agni.Redis\"\n\nasync fn go(store: redis.Redis) {\n    ", "let n = await store.add(\"key\", 1, |)", ["seconds:"]),
            (Drafts, "let n = await draft.|", ["add", "add_many", "count", "last", "lines", "line_at", "find", "with_room"]),
            (Drafts, "let n = await drafts.|", ["Draft", "DraftError", "open", "together"]),
            ("use package \"Agni.Drafts\"\n\nrecord Pair {\n    x: Int\n    y: Int\n}\n\nfn go(drafts: Pair) {\n    ",
                "let n = drafts.|", ["x", "y"]),
            ("async fn go() {\n    ", "let n = await sqlite.|", []),
        })
        {
            string text = before + line.Replace("|", string.Empty, StringComparison.Ordinal) + "\n}\n";
            await samples.ChangeAsync("main.agni", text, cancellationToken).ConfigureAwait(false);
            JsonNode? found = await samples.RequestAsync("textDocument/completion", samples.At("main.agni", text, line), cancellationToken).ConfigureAwait(false);
            Check.SameItems(expected, found!.AsArray().Select(static item => (string)item!["label"]!), line);
        }

        const string Read = "fn read(body: Text) -> Result<List<Int>, JsonError> {\n    return from_json(body)\n}\n\nfn told(error: JsonError) {\n    ";
        foreach ((string line, bool only, string[] expected) in new (string, bool, string[])[]
        {
            ("let k = error.|", true, ["kind", "problems"]),
            ("let k = error.prbl|", true, ["problems"]),
            ("for problem in error.problems {\n        print(problem.|)\n    }", true, ["place", "message"]),
            ("let q = |1", false, ["from_json", "to_json", "JsonError", "JsonProblem"]),
        })
        {
            string text = Read + line.Replace("|", string.Empty, StringComparison.Ordinal) + "\n}\n";
            await editor.ChangeAsync("main.agni", text, cancellationToken).ConfigureAwait(false);
            JsonNode? found = await editor.RequestAsync("textDocument/completion", editor.At("main.agni", text, line), cancellationToken).ConfigureAwait(false);
            string[] labels = [.. found!.AsArray().Select(static item => (string)item!["label"]!)];
            Check.SameItems(expected, only ? labels : labels.Intersect(expected), line);
        }
    }

    [Test]
    private static async Task Outline_and_buttons_list_the_file(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync("doubles", cancellationToken).ConfigureAwait(false);
        await editor.OpenAsync("b.agni", cancellationToken).ConfigureAwait(false);
        JsonNode? outline = await editor.RequestAsync("textDocument/documentSymbol", editor.Document("b.agni"), cancellationToken).ConfigureAwait(false);
        Check.SameItems(["Box", "go", "adds", "adds two"], outline!.AsArray().Select(static item => (string)item!["name"]!));
        JsonNode? buttons = await editor.RequestAsync("textDocument/codeLens", editor.Document("b.agni"), cancellationToken).ConfigureAwait(false);
        Check.SameItems(["Verify promises", "Run tests with this name", "Run test"], buttons!.AsArray().Select(static item => (string)item!["command"]!["title"]!));
    }

    [Test]
    private static async Task Formatting_gives_the_standard_layout(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync(null, cancellationToken).ConfigureAwait(false);
        string text = await editor.OpenAsync("main.agni", cancellationToken, "fn  main( ) {\n  print( \"é 😀\" )\n}\n").ConfigureAwait(false);
        JsonNode? edits = await editor.RequestAsync("textDocument/formatting", editor.Document("main.agni"), cancellationToken).ConfigureAwait(false);
        Check.Equal("fn main() {\n    print(\"é 😀\")\n}\n", Edits.Apply(text, edits!));
    }
}
