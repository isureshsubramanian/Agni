using System.Globalization;
using System.Text.Json;
using Agni.Semantics;
using Agni.TestRunner;
using Agni.Web.Tests.Lines;
using Agni.Web.Tests.Routes;

namespace Agni.Web.Tests.Tools;

internal static class PageTests
{
    private const string Item = "pub record Item {\n    id: Int\n    name: Text\n}\n\n";

    private const string Cut = "page.cut(rows, fn(item: Item) -> Int { return item.id })";

    private static readonly string[] Five =
        ["insert into item (id, name) values (1, 'tea'), (2, 'jam'), (3, 'cake'), (4, 'bread'), (5, 'milk')"];

    [Test]
    private static async Task Paging_rules_are_checked(CancellationToken cancellationToken)
    {
        string route = RouteCode.Intent + "get \"/items\" access public";
        string listed = "fn items(page: PageRequest) -> Page<Item> {\n    let rows: List<Item> = []\n    return " + Cut + "\n}\n";
        (string Code, string Source, string Says)[] rows =
        [
            ("AGNI4030", route + " with rows: 20\nfn items() -> List<Item> {\n    return []\n}\n", "page: PageRequest"),
            ("AGNI4031", route + "\nfn items() -> Int {\n    return made().rows\n}\n\nfn made() -> PageRequest {\n    return PageRequest(after: 0, rows: 1, fetch: 2)\n}\n", "never makes one"),
            ("AGNI4031", RouteCode.Intent + "pub fn empty() -> Page<Item> {\n    return Page<Item>(items: [], next: None)\n}\n", "checks that the markers rise"),
            ("AGNI4031", RouteCode.Intent + "post \"/items\" access public\nfn items(page: PageRequest form) -> Int {\n    return page.fetch\n}\n", "Leave out 'form'"),
            ("AGNI4031", RouteCode.Intent + "get \"/items?text={text}\" access public\nfn items(text: Text) -> Int {\n    let made: Result<PageRequest, JsonError> = from_json(text)\n    return made.unwrap().fetch\n}\n", "never makes one"),
            ("AGNI4031", RouteCode.Intent + "get \"/items?text={text}\" access public\nfn items(text: Text) -> Int {\n    let made: Result<List<Page<Item>>, JsonError> = from_json(text)\n    return made.unwrap().length\n}\n", "checks that the markers rise"),
            ("AGNI4031", "async fn main() {\n    let made: PageRequest = read_settings().unwrap()\n    print(\"{made.fetch}\")\n}\n", "never makes one"),
            ("AGNI4031", route + "\nfn items(page: PageRequest) -> Int {\n    var more: PageRequest = page\n    more.fetch = 1000000\n    return more.fetch\n}\n", "fields are only read"),
            ("AGNI4031", route + "\nfn items(page: PageRequest) -> Page<Item> {\n    var made: Page<Item> = page.cut([Item(id: 1, name: \"tea\")], fn(item: Item) -> Int { return item.id })\n    mut made.items.push(Item(id: 1, name: \"tea\"))\n    return made\n}\n", "fields are only read"),
            (string.Empty, route + "\nfn items(page: PageRequest) -> Page<Item> {\n    let asked: PageRequest? = Some(page)\n    var made: Page<Item> = page.cut([Item(id: 1, name: \"tea\")], fn(item: Item) -> Int { return item.id })\n    made = page.cut([Item(id: 2, name: \"tea\")], fn(item: Item) -> Int { return item.id })\n    return made\n}\n\ntest \"pages may change\" {\n    var asked: PageRequest = PageRequest(after: 3, rows: 1, fetch: 2)\n    asked.fetch = 9\n    assert asked.fetch == 9\n}\n", string.Empty),
            ("AGNI4032", RouteCode.Intent + "get \"/items?after={after}\" access public\nfn items(after: Int?, page: PageRequest) -> Int {\n    return 1\n}\n", "'after' in the query"),
            ("AGNI4032", route + "\nfn items(page: PageRequest, other: PageRequest) -> Int {\n    return 1\n}\n", "one PageRequest"),
            ("AGNI4033", route + "\nfn items(page: PageRequest) -> Int {\n    return page.size()\n}\n", "no 'size'"),
            ("AGNI4033", route + "\nfn items(page: PageRequest) -> Page<Item> {\n    return page.cut([])\n}\n", "two values"),
            ("AGNI4033", route + "\nfn items(page: PageRequest) -> Page<Item> {\n    return page.cut(5, fn(item: Item) -> Int { return item.id })\n}\n", "list of rows"),
            ("AGNI4033", route + "\nfn items(page: PageRequest) -> Page<Item> {\n    let rows: List<Item> = []\n    return page.cut(rows, fn(item: Item) -> Text { return item.name })\n}\n", "gives back its marker"),
            ("AGNI4033", route + "\nfn items(page: PageRequest) -> Int {\n    return cut_any(page, [1])\n}\n\nfn cut_any<T>(page: PageRequest, rows: List<T>) -> Int {\n    return page.cut(rows, fn(item: T) -> Int { return 1 }).items.length\n}\n", "type parameter"),
            (string.Empty, route + " with rows: 1000\n" + listed, string.Empty),
            (string.Empty, route + "\nfn items(page: PageRequest) -> Result<Page<Item>, Trouble> {\n    let rows: List<Item> = []\n    return Ok(" + Cut + ")\n}\n", string.Empty),
            (string.Empty, route + "\nfn items(page: PageRequest) -> Text {\n    return \"{page.after} {page.rows} {page.fetch}\"\n}\n", string.Empty),
            (string.Empty, route + "\nfn items() -> List<Item> {\n    return []\n}\n", string.Empty),
            (string.Empty, route + "\n" + listed + "\ntest \"pages by hand\" {\n    let page: Page<Item> = Page<Item>(items: [], next: Some(3))\n    let asked: PageRequest = PageRequest(after: 3, rows: 1, fetch: 2)\n    assert page.next == Some(3) and asked.fetch == 2\n}\n", string.Empty),
        ];
        const string Trouble = "choice Trouble {\n    Gone status 404 \"Gone\"\n}\n\n";
        foreach (var row in rows)
        {
            CheckedFile file = await RouteCode.CheckAsync(Item + Trouble + row.Source, cancellationToken).ConfigureAwait(false);
            string[] errors = [.. RouteCode.Errors(file.AllDiagnostics).Distinct()];
            Check.Equal(row.Code, string.Join(",", errors), row.Source + "\n" + RouteCode.Shown(file.AllDiagnostics));
            if (row.Code.Length > 0)
            {
                Check.Contains(row.Says, file.AllDiagnostics.First(d => d.Code == row.Code).Message);
            }
        }

        CheckedFile plain = await RouteCode.CheckAsync(Item + "fn items(page: PageRequest) -> Int {\n    return 1\n}\n", cancellationToken, web: false).ConfigureAwait(false);
        Check.True(plain.HasErrors, "a program without [web] has no PageRequest");
    }

    [Test]
    private static async Task Pages_answer_over_the_server_and_a_changing_list_loses_nothing(CancellationToken cancellationToken)
    {
        using LinesKit kit = await ToolsKit.ShopAsync("pages", "shop", cancellationToken, Five).ConfigureAwait(false);
        string program = await kit.CompileAsync(cancellationToken).ConfigureAwait(false);
        const string Tea = "{\"id\":1,\"name\":\"tea\"}";
        const string Jam = "{\"id\":2,\"name\":\"jam\"}";
        const string Cake = "{\"id\":3,\"name\":\"cake\"}";
        const string Bread = "{\"id\":4,\"name\":\"bread\"}";
        const string Milk = "{\"id\":5,\"name\":\"milk\"}";
        (string Path, int Status, string Shows)[] rows =
        [
            ("/items", 200, "{\"items\":[" + string.Join(',', Tea, Jam, Cake, Bread, Milk) + "],\"next\":null}"),
            ("/items?rows=2", 200, "{\"items\":[" + Tea + "," + Jam + "],\"next\":2}"),
            ("/items?after=2&rows=2", 200, "{\"items\":[" + Cake + "," + Bread + "],\"next\":4}"),
            ("/items?rows=2&after=4", 200, "{\"items\":[" + Milk + "],\"next\":null}"),
            ("/items?after=5", 200, "{\"items\":[],\"next\":null}"),
            ("/items?rows=200", 200, "\"next\":null"),
            ("/items?rows=201", 400, "{\"place\":\"rows\",\"message\":\"must be a whole number from 1 to 200\"}"),
            ("/items?rows=0", 400, "{\"place\":\"rows\",\"message\":\"must be a whole number from 1 to 200\"}"),
            ("/items?rows=", 400, "{\"place\":\"rows\""),
            ("/items?after=-1", 400, "{\"place\":\"after\",\"message\":\"must be a whole number of 0 or more\"}"),
            ("/items?after=x&rows=2", 400, "{\"place\":\"after\",\"message\":\"must be a whole number of 0 or more\"}"),
            ("/items?after=01", 400, "{\"place\":\"after\""),
            ("/items?after=99999999999999999", 400, "{\"place\":\"after\""),
            ("/items?%61fter=1&after=2", 400, "{\"place\":\"after\",\"message\":\"is given twice\"}"),
            ("/items?rows=%31%30%30%30", 400, "{\"place\":\"rows\""),
            ("/items?rows=+7", 400, "{\"place\":\"rows\""),
            ("/items?rows=%D9%A7", 400, "{\"place\":\"rows\""),
            ("/items?after=9223372036854775807", 400, "{\"place\":\"after\""),
            ("/items?after=9007199254740991&rows=200", 200, "{\"items\":[],\"next\":null}"),
            ("/items?after=1&after=2", 400, "{\"place\":\"after\",\"message\":\"is given twice\"}"),
            ("/asked", 200, "0 50 51"),
            ("/asked?after=7&rows=3", 200, "7 3 4"),
            ("/asked?rows=51", 400, "{\"place\":\"rows\",\"message\":\"must be a whole number from 1 to 50\"}"),
            ("/asked?word=tea", 200, "0 50 51"),
            ("/all", 200, "[" + string.Join(',', Tea, Jam, Cake, Bread, Milk) + "]"),
            ("/newest", 500, "\"title\":\"Something went wrong\""),
        ];
        await using ToolsKit.ServedPages site = await ToolsKit.ServeAsync(kit, program, cancellationToken).ConfigureAwait(false);
        foreach (var row in rows)
        {
            (int status, string body) = await site.GetAsync(row.Path, cancellationToken).ConfigureAwait(false);
            Check.Equal(row.Status, status, row.Path + "\n" + body);
            Check.Contains(row.Shows, body);
        }

        string many = "insert into item (id, name) values " + string.Join(", ", Enumerable.Range(1, 60).Select(static i => "(" + (i * 10).ToString(CultureInfo.InvariantCulture) + ", 'item')"));
        await RealSqlite.RunAsync(kit.Database, cancellationToken, "delete from item", many).ConfigureAwait(false);
        string[][] changes =
        [
            [],
            ["delete from item where id in (20, 90)", "insert into item (id, name) values (25, 'new'), (95, 'new')"],
            ["delete from item where id in (100, 110, 600)", "insert into item (id, name) values (605, 'new')"],
            ["update item set name = 'changed' where id = 300"],
        ];
        var removed = new HashSet<long> { 20, 90, 100, 110, 600 };
        (int firstStatus, string first) = await site.GetAsync("/items", cancellationToken).ConfigureAwait(false);
        Check.Equal(200, firstStatus, first);
        Check.Equal(50, Items(first).Count, "a page holds 50 rows unless the visitor asks");
        Check.Equal(500L, Next(first), "the marker of the next page is the last id");
        var seen = new List<long>();
        long? after = 0;
        int step = 0;
        while (after is { } marker)
        {
            await RealSqlite.RunAsync(kit.Database, cancellationToken, step < changes.Length ? changes[step] : []).ConfigureAwait(false);
            (int status, string body) = await site.GetAsync("/items?rows=7&after=" + marker.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
            Check.Equal(200, status, body);
            seen.AddRange(Items(body));
            after = Next(body);
            step++;
            Check.True(step < 40, "the walk ends");
        }

        long[] stayed = [.. Enumerable.Range(1, 60).Select(static i => (long)i * 10).Where(id => !removed.Contains(id))];
        Check.Equal(seen.Count, seen.Distinct().Count(), "no row is seen twice: " + string.Join(",", seen));
        Check.True(stayed.All(seen.Contains), "every row that stayed is seen: " + string.Join(",", stayed.Except(seen)));
        Check.True(seen.SequenceEqual(seen.Order()), "the rows come in the order of their markers");
        await site.DisposeAsync().ConfigureAwait(false);
        Check.Contains("the markers of a page do not rise: \\u0027cut\\u0027 got the marker 4 after 5, so rows would be skipped or repeated", site.Log);
        Check.Contains("at main.agni:23:15", site.Log);

        string paged = RouteCode.Folder("paged");
        await File.WriteAllTextAsync(Path.Combine(paged, "agni.toml"), "name = \"paged\"\n\n[web]\n", cancellationToken).ConfigureAwait(false);
        foreach ((string name, string text) in ToolsKit.Parts("pages", "paged"))
        {
            await File.WriteAllTextAsync(Path.Combine(paged, name), text, cancellationToken).ConfigureAwait(false);
        }

        (int code, string output, string error) = await ToolsKit.CliAsync(paged, ["test", "main.agni"], cancellationToken).ConfigureAwait(false);
        Directory.Delete(paged, recursive: true);
        Check.Equal(1, code, output + error);
        Check.Contains("4 passed, 1 failed", output);
        Check.Contains("got the marker 0 after 0", output);
        Check.Contains("words.agni:3:12", output);
    }

    private static List<long> Items(string body)
    {
        using JsonDocument json = JsonDocument.Parse(body);
        return [.. json.RootElement.GetProperty("items").EnumerateArray().Select(static item => item.GetProperty("id").GetInt64())];
    }

    private static long? Next(string body)
    {
        using JsonDocument json = JsonDocument.Parse(body);
        JsonElement next = json.RootElement.GetProperty("next");
        return next.ValueKind == JsonValueKind.Null ? null : next.GetInt64();
    }
}
