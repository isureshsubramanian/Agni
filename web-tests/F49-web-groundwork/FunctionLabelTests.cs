using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.TestRunner;

namespace Agni.Web.Tests.Groundwork;

internal static class FunctionLabelTests
{
    private const string Foreign = """
        foreign "System.IO.File" {
            fn Exists(path: Text) -> Bool
        }

        fn look(name: Text) -> Bool {
            return Exists(name)
        }

        """;

    private const string Shapes = """
        interface Store {
            fn keep(n: Int) -> Int
        }

        record Memory: Store {
            size: Int

            fn keep(n: Int) -> Int {
                return n + size
            }
        }

        record Disk: Store {
            name: Text

            fn keep(n: Int) -> Int {
                if look(name) {
                    return n
                }
                return 0
            }
        }

        """;

    private const string Values = """
        fn apply(n: Int, work: fn(Int) -> Int) -> Int {
            return work(n)
        }

        record Job {
            work: fn(Int) -> Int
        }

        fn other(n: Int) -> Int {
            if look("a") {
                return apply(n, fn(m: Int) -> Int { return m + 1 })
            }
            return apply(n, risky)
        }

        fn risky(n: Int) -> Int {
            if look("b") {
                return n
            }
            return 0
        }

        """;

    private static readonly (string Name, string Source, string Labels, string? Reading)[] Calls =
    [
        ("plain", "fn f(n: Int) -> Int {\n    return n + 1\n}\n", "", null),
        ("read", LabelKit.Database + "async fn f(db: Database) -> Result<List<Item>, DbError> {\n    return await load(db)\n}\n",
            "reads database", "f reads the database through load"),
        ("change", LabelKit.Database + "async fn middle(db: Database) -> Result<Int, DbError> {\n    return await save_log(db)\n}\n\nasync fn f(db: Database) -> Result<Int, DbError> {\n    return await middle(db)\n}\n",
            "changes database", "f changes the database through middle, then save_log"),
        ("change_read", LabelKit.Database + "async fn f(db: Database) -> Result<List<Item>, DbError> {\n    return await db.change_read(sql\"insert into item (id) values (1) returning id\", most: 5)\n}\n",
            "changes database", "f changes the database"),
        ("transaction", LabelKit.Database + "async fn f(db: Database) -> Result<Int, DbError> {\n    await transaction db {\n        let items: List<Item> = await db.read(sql\"select id from item\", most: 1)?\n    }?\n    return Ok(1)\n}\n",
            "reads database, changes database", "f changes the database"),
        ("foreign", Foreign + "fn f() -> Bool {\n    return look(\"a\")\n}\n",
            "reads database, changes database, network, reads files, writes files, other .NET code", "f runs other .NET code through look, which calls the .NET method System.IO.File.Exists"),
        ("promise only", Foreign + "fn good(n: Int) -> Bool {\n    return n > 0\n}\n\nfn f(n: Int) -> Int\n    requires good(n)\n    ensures good(result)\n{\n    return n\n}\n\ntest \"f\" {\n    assert look(\"a\") or f(1) == 1\n}\n", "", null),
        ("interface", Foreign + Shapes + "fn f() -> Int {\n    return through(Memory(size: 1))\n}\n\nfn through(store: Store) -> Int {\n    return store.keep(1)\n}\n",
            "reads database, changes database, network, reads files, writes files, other .NET code", "f runs other .NET code through through, then Disk.keep, then look, which calls the .NET method System.IO.File.Exists"),
        ("own harmless value", Foreign + Values + "fn f(n: Int) -> Int {\n    return apply(n, fn(m: Int) -> Int { return m * 2 })\n}\n", "", null),
        ("own risky value", Foreign + Values + "fn f(n: Int) -> Int {\n    return apply(n, risky)\n}\n",
            "reads database, changes database, network, reads files, writes files, other .NET code", "f runs other .NET code through risky, then look, which calls the .NET method System.IO.File.Exists"),
        ("value given by the caller", Foreign + Values + "fn f(job: Job) -> Int {\n    let work = job.work\n    return work(1)\n}\n",
            "reads database, changes database, network, reads files, writes files, other .NET code", "f runs other .NET code through risky, then look, which calls the .NET method System.IO.File.Exists"),
        ("sequence", Foreign + "fn numbers() -> Seq<Int> {\n    if look(\"a\") {\n        yield 1\n    }\n}\n\nfn f(items: Seq<Int>) -> Int {\n    var total = 0\n    for item in items {\n        if total < 100 and item < 100 and item > 0 {\n            total += item\n        }\n    }\n    return total\n}\n",
            "reads database, changes database, network, reads files, writes files, other .NET code", "f runs other .NET code through numbers, then look, which calls the .NET method System.IO.File.Exists"),
        ("function value that reads a sequence", Foreign + "fn numbers() -> Seq<Int> {\n    if look(\"a\") {\n        yield 1\n    }\n}\n\nfn other() -> Int {\n    let items = numbers()\n    return f(fn() -> Int { return items.to_list().length })\n}\n\nfn f(work: fn() -> Int) -> Int {\n    return work()\n}\n",
            "reads database, changes database, network, reads files, writes files, other .NET code", "f runs other .NET code through the function value made on line 16, then numbers, then look, which calls the .NET method System.IO.File.Exists"),
        ("sequence that calls a function value, in a keeper", Foreign + Values + "fn mapped(work: fn(Int) -> Int) -> Seq<Int> {\n    yield work(1)\n}\n\nkeeper Hold {\n    var items: Seq<Int>\n}\n\nfn make() -> Hold {\n    return Hold(items: mapped(risky))\n}\n\nfn f(hold: Hold) -> Int {\n    let items = with hold {\n        hold.items\n    }\n    return items.to_list().length\n}\n",
            "reads database, changes database, network, reads files, writes files, other .NET code", "f runs other .NET code through mapped, then risky, then look, which calls the .NET method System.IO.File.Exists"),
        ("database and harmless value", Foreign + Values + LabelKit.Database + "async fn f(db: Database) -> Result<Int, DbError> {\n    let items = await load(db)?\n    return Ok(apply(items.length, fn(m: Int) -> Int { return m }))\n}\n",
            "reads database", "f reads the database through load"),
    ];

    [Test]
    private static Task Labels_follow_every_kind_of_call(CancellationToken cancellationToken)
    {
        var wrong = new List<string>();
        foreach ((string name, string source, string labels, string? reading) in Calls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                FunctionReach reach = FunctionReach.Of(LabelKit.Lower(source).Program);
                FunctionLabels found = reach.LabelsOf("f");
                Check.Equal(labels, string.Join(", ", FunctionLabelNames.Names(found)), name);
                FunctionLabels last = FunctionLabelNames.In(found).LastOrDefault();
                Check.Equal(reading, reach.PathTo("f", last)?.Reading, name);
            }
            catch (CheckFailedException exception)
            {
                wrong.Add(name + ": " + exception.Message);
            }
        }

        Check.True(wrong.Count == 0, string.Join("\n", wrong));
        return Task.CompletedTask;
    }

    [Test]
    private static Task A_gained_label_needs_approval(CancellationToken cancellationToken)
    {
        const string ReadOnly = LabelKit.Database + "INTENT Lists.\npub async fn f(db: Database) -> Result<Int, DbError> {\n    let items = await load(db)?\n    return Ok(items.length)\n}\n";
        const string Harmless = LabelKit.Database + "INTENT Lists.\npub async fn f(db: Database) -> Result<Int, DbError> {\n    return Ok(1)\n}\n";
        const string Private = LabelKit.Database + "INTENT Lists.\nasync fn f(db: Database) -> Result<Int, DbError> {\n    return await save_log(db)\n}\n";
        string changing = ReadOnly.Replace("    return Ok(items.length)", "    let _ = await save_log(db)?\n    return Ok(items.length)", StringComparison.Ordinal);
        string added = ReadOnly + "\nINTENT Saves.\npub async fn g(db: Database) -> Result<Int, DbError> {\n    return await save_log(db)\n}\n";
        const string Gained = "f can now touch more than a person approved (changes database): f changes the database through save_log. A person must approve it.";
        (string Name, string Approved, string Now, string[] Expected, bool OldLock)[] rows =
        [
            ("same", ReadOnly, ReadOnly, [], false),
            ("gained", ReadOnly, changing, [Gained], false),
            ("lost", changing, ReadOnly, [], false),
            ("lost all", ReadOnly, Harmless, [], false),
            ("new function", ReadOnly, added, ["g can now touch more than a person approved (changes database): g changes the database through save_log. A person must approve it."], false),
            ("made public", Private, Private.Replace("\nasync fn f", "\npub async fn f", StringComparison.Ordinal), [Gained], false),
            ("old lock file", ReadOnly, changing, [], true),
        ];
        foreach ((string name, string approved, string now, string[] expected, bool oldLock) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Baseline baseline = Approve(approved, oldLock);
            (SourceFile source, ContractSheet sheet) = LabelKit.Sheet(now);
            Diagnostic[] found = [.. ApprovalLock.Compare(sheet, baseline, source).Where(static d => d.Message.Contains("touch", StringComparison.Ordinal))];
            Check.SameItems(expected, found.Select(static d => d.Message), name);
            Check.True(found.All(static d => d is { Severity: Severity.Error, Code: "AGNI3040" }), name);
        }

        Check.Contains("f now touches reads database: f reads the database through load",
            string.Join("\n", BaselineChanges.Describe(LabelKit.Sheet(ReadOnly).Sheet, Approve(ReadOnly, oldLock: true))));
        Check.SameItems(["f no longer touches changes database"], BaselineChanges.Describe(LabelKit.Sheet(ReadOnly).Sheet, Approve(changing, oldLock: false))
            .Where(static line => line.Contains("touches", StringComparison.Ordinal)));
        Check.Contains("the \"touches\" of f holds something other than",
            string.Join("\n", Baseline.Read(Json(ReadOnly).Replace("\"reads database\"", "\"reads databases\"", StringComparison.Ordinal)).Problems));
        return Task.CompletedTask;
    }

    [Test]
    private static async Task The_commands_show_the_labels(CancellationToken cancellationToken)
    {
        using var kit = new LabelKit();
        const string Before = Foreign + "INTENT Says if it is there.\npub fn has_note() -> Bool {\n    return look(\"a\")\n}\n\nINTENT Doubles.\npub fn double(n: Int) -> Int\n    requires n > 0 and n < 1000\n{\n    return n * 2\n}\n";
        await kit.WriteAsync("note.agni", Before, cancellationToken).ConfigureAwait(false);
        const string All = "reads database, changes database, network, reads files, writes files, other .NET code";
        const string Reason = "has_note can touch anything outside the program through look, which calls the .NET method System.IO.File.Exists";
        string sheet = await kit.AgniAsync(0, cancellationToken, "contracts", "note.agni").ConfigureAwait(false);
        Check.Contains($"   Touches: {All}\n     {Reason}\n", sheet);
        Check.Contains("   Touches: nothing outside the program\n", sheet);
        Check.Contains($"has_note\n  Touches: {All}\n    {Reason}\n", await kit.AgniAsync(0, cancellationToken, "explain", "note.agni:has_note").ConfigureAwait(false));
        Check.Contains("double\n  Touches: nothing outside the program\n", await kit.AgniAsync(0, cancellationToken, "explain", "note.agni:double").ConfigureAwait(false));
        foreach (string[] command in (string[][])[["contracts", "note.agni", "--json"], ["explain", "note.agni:has_note", "--json"]])
        {
            using JsonDocument json = JsonDocument.Parse(await kit.AgniAsync(0, cancellationToken, command).ConfigureAwait(false));
            JsonElement function = json.RootElement.GetProperty("functions").EnumerateArray().Single(static f => f.GetProperty("name").GetString() == "has_note");
            Check.Equal(All, string.Join(", ", function.GetProperty("touches").EnumerateArray().Select(static t => t.GetString())));
            Check.Equal(Reason, function.GetProperty("touchReasons").EnumerateArray().Single().GetString());
        }

        await kit.AgniAsync(0, cancellationToken, "contracts", "note.agni", "--approve").ConfigureAwait(false);
        await kit.AgniAsync(0, cancellationToken, "check", "note.agni").ConfigureAwait(false);
        await kit.WriteAsync("note.agni", Before.Replace("    return n * 2", "    if look(\"b\") {\n        return 1\n    }\n    return n * 2", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        Check.Contains("double can now touch more than a person approved", await kit.AgniAsync(1, cancellationToken, "check", "note.agni").ConfigureAwait(false));
    }

    [Test]
    private static async Task Packages_bring_their_own_labels(CancellationToken cancellationToken)
    {
        const string Library = Foreign + """
            INTENT A store.
            pub interface Shelf {
                INTENT Keeps a number.
                fn keep(n: Int) -> Int
            }

            INTENT Harmless.
            pub fn plain(n: Int) -> Int
                requires n > 0 and n < 1000
            {
                return n * 2
            }

            INTENT Looks at a file.
            pub fn risky(n: Int) -> Int {
                if look("a") {
                    return n
                }
                return 0
            }

            INTENT Uses a store.
            pub fn use_shelf(shelf: Shelf) -> Int {
                return shelf.keep(1)
            }

            """;
        const string Buyer = """
            use package "Shop"

            foreign "System.IO.File" {
                fn Exists(path: Text) -> Bool
            }

            record Disk: shop.Shelf {
                size: Int

                fn keep(n: Int) -> Int {
                    if Exists("a") {
                        return n
                    }
                    return size
                }
            }

            INTENT Plain.
            pub fn a() -> Int {
                return shop.plain(1)
            }

            INTENT Risky.
            pub fn b() -> Int {
                return shop.risky(1)
            }

            INTENT Hands over its own store.
            pub fn c() -> Int {
                return shop.use_shelf(Disk(size: 1))
            }

            """;
        const string Other = "use package \"Shop\"\n\n" + Foreign + """
            record Hidden: shop.Shelf {
                size: Int

                fn keep(n: Int) -> Int {
                    if look("a") {
                        return n
                    }
                    return size
                }
            }

            INTENT Makes a hidden store.
            pub fn make() -> shop.Shelf {
                return Hidden(size: 1)
            }

            """;
        const string Everything = "can touch anything outside the program through";
        (bool WithLabels, string A, string B, string C)[] rows =
        [
            (true, "Touches: nothing outside the program", $"b {Everything} shop.risky\n", $"c {Everything} Disk.keep, which calls the .NET method System.IO.File.Exists\n"),
            (false, $"a {Everything} shop.plain, which comes from the package shop, and that package does not say what it touches\n", $"b {Everything} shop.risky, which comes", $"c {Everything} "),
        ];
        foreach ((bool withLabels, string a, string b, string c) in rows)
        {
            using var kit = new LabelKit();
            await kit.OpenFeedAsync(cancellationToken).ConfigureAwait(false);
            await kit.PackAsync("shop", Library, withLabels, cancellationToken).ConfigureAwait(false);
            await kit.WriteAsync("agni.toml", "name = \"buyer\"\n\n[packages]\nShop = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
            await kit.WriteAsync("main.agni", Buyer, cancellationToken).ConfigureAwait(false);
            string sheet = await kit.AgniAsync(0, cancellationToken, "contracts", "main.agni").ConfigureAwait(false);
            foreach (string expected in (string[])[a, b, c])
            {
                Check.Contains(expected, sheet);
            }

            await kit.AgniAsync(0, cancellationToken, "verify", "main.agni", "--libraries").ConfigureAwait(false);
            if (!withLabels)
            {
                continue;
            }

            LibraryPackageRead package = LibraryPackages.Read(Path.Combine(kit.Folder, "feed", LibraryPackages.FileName("shop", "1.0.0")));
            Check.DoesNotContain("ouches", Encoding.UTF8.GetString(package.StoredContract.Span));
            await kit.PackAsync("other", Other, withLabels, cancellationToken, "\n[packages]\nShop = \"1.0.0\"\n").ConfigureAwait(false);
            await kit.WriteAsync("agni.toml", "name = \"buyer\"\n\n[packages]\nShop = \"1.0.0\"\nother = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
            await kit.WriteAsync("main.agni", "use package \"Shop\"\nuse package \"other\"\n\nINTENT Hands over a store that another package hides.\npub fn d() -> Int {\n    return shop.use_shelf(other.make())\n}\n", cancellationToken).ConfigureAwait(false);
            Check.Contains("d can touch anything outside the program", await kit.AgniAsync(0, cancellationToken, "contracts", "main.agni").ConfigureAwait(false));
        }
    }

    private static Baseline Approve(string source, bool oldLock)
    {
        string json = Json(source);
        if (oldLock)
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
            root.Remove("checksTouches");
            foreach (var function in root["functions"]!.AsArray())
            {
                function!.AsObject().Remove("touches");
            }

            json = root.ToJsonString();
        }

        (Baseline? baseline, IReadOnlyList<string> problems) = Baseline.Read(json);
        Check.True(baseline is not null, "the approval file reads: " + string.Join("; ", problems));
        return baseline!;
    }

    private static string Json(string source)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            SheetOutput.Write(writer, LabelKit.Sheet(source).Sheet, forBaseline: true);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
