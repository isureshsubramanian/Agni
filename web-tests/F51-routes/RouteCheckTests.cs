using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;

namespace Agni.Web.Tests.Routes;

internal static class RouteCheckTests
{
    [Test]
    private static async Task Each_wrong_route_gives_its_own_code(CancellationToken cancellationToken)
    {
        (string Code, string Route, string Function)[] rows =
        [
            ("AGNI3880", "get \"/a\" access public\n", "\nfn a() {\n}"),
            ("AGNI3880", "get \"/a\" access public\n", RouteCode.Intent + "fn a() {\n}"),
            ("AGNI3880", "get \"/a\" access public\n", "test \"a\" {\n}"),
            ("AGNI3880", "get \"/a\" access public\n", "record Box {\n    n: Int\n}"),
            ("AGNI3881", "get \"/a\"", "fn a() {\n}"),
            ("AGNI3881", "get \"/a\" access", "fn a() {\n}"),
            ("AGNI3881", "get \"/a\" access public with seconds: 5 needs fresh", "fn a() {\n}"),
            ("AGNI3881", "get \"/a\" access Staff or", "fn a() {\n}"),
            ("AGNI3881", "get \"/a\" access key", "fn a() {\n}"),
            ("AGNI3881", "get \"/a\" access public with seconds 5", "fn a() {\n}"),
            ("AGNI3881", "get \"/a\" access public with seconds: \"5\"", "fn a() {\n}"),
            ("AGNI3881", "get \"/a\" access signed_in needs", "fn a() {\n}"),
            ("AGNI3881", "get \"/a\" access public extra", "fn a() {\n}"),
            ("AGNI3882", "get \"a\" access public", "fn a() {\n}"),
            ("AGNI3882", "get \"\" access public", "fn a() {\n}"),
            ("AGNI3882", "get \"/a/\" access public", "fn a() {\n}"),
            ("AGNI3882", "get \"/a/" + "/b\" access public", "fn a() {\n}"),
            ("AGNI3882", "get \"/a/./b\" access public", "fn a() {\n}"),
            ("AGNI3882", "get \"/a/..\" access public", "fn a() {\n}"),
            ("AGNI3882", "get \"/Items\" access public", "fn a() {\n}"),
            ("AGNI3882", "get \"/caf%C3%A9\" access public", "fn a() {\n}"),
            ("AGNI3882", "get \"/a b\" access public", "fn a() {\n}"),
            ("AGNI3882", "get \"/items/x{id}\" access public", "fn a(id: Int) {\n}"),
            ("AGNI3882", "get \"/items/{id}{n}\" access public", "fn a(id: Int, n: Int) {\n}"),
            ("AGNI3882", "get \"/items/{Id}\" access public", "fn a(id: Int) {\n}"),
            ("AGNI3882", "get \"/items/{id + 1}\" access public", "fn a(id: Int) {\n}"),
            ("AGNI3882", "get \"/items/\\{id\\}\" access public", "fn a(id: Int) {\n}"),
            ("AGNI3882", "get \"/items?\" access public", "fn a() {\n}"),
            ("AGNI3882", "get \"/items?word\" access public", "fn a(word: Text?) {\n}"),
            ("AGNI3882", "get \"/items?word=word\" access public", "fn a(word: Text?) {\n}"),
            ("AGNI3882", "get \"/items?Word={word}\" access public", "fn a(word: Text?) {\n}"),
            ("AGNI3882", "get \"/items?w={x}&w={y}\" access public", "fn a(x: Text?, y: Text?) {\n}"),
            ("AGNI3882", "get \"/items?w={x}&\" access public", "fn a(x: Text?) {\n}"),
            ("AGNI3883", "get \"/account\" access public", "fn a() {\n}"),
            ("AGNI3883", "post \"/account/name\" access signed_in", "fn a() {\n}"),
            ("AGNI3883", "get \"/health\" access public", "fn a() {\n}"),
            ("AGNI3884", "get \"/a\" access public or signed_in", "fn a() {\n}"),
            ("AGNI3884", "get \"/a\" access Staff or public", "fn a() {\n}"),
            ("AGNI3884", "get \"/a\" access Staff or Staff", "fn a() {\n}"),
            ("AGNI3884", "get \"/a\" access signed_in or Staff", "fn a() {\n}"),
            ("AGNI3884", "get \"/a\" access Staff or key StockFeed or signed_in", "fn a() {\n}"),
            ("AGNI3884", "get \"/a\" access Unknown", "fn a() {\n}"),
            ("AGNI3884", "get \"/a\" access Boss", "fn a() {\n}"),
            ("AGNI3884", "get \"/a\" access Item", "fn a() {\n}"),
            ("AGNI3884", "get \"/a\" access Some", "fn a() {\n}"),
            ("AGNI3884", "get \"/a\" access key Missing", "fn a() {\n}"),
            ("AGNI3884", "get \"/a\" access Staff or Packers", "fn a() {\n}"),
            ("AGNI3884", "get \"/a\" access key StockFeed or StockFeed", "fn a() {\n}"),
            ("AGNI3885", "get \"/a\" access public needs fresh", "fn a() {\n}"),
            ("AGNI3996", "put \"/items/{id}\" access Manager needs fresh, device", "fn a(id: Int, note: Note form) {\n}"),
            ("AGNI3996", "put \"/notes/{id}\" access signed_in needs device", "fn a(id: Int, note: Note) {\n}"),
            ("AGNI3885", "get \"/a\" access Staff or key StockFeed needs device", "fn a() {\n}"),
            ("AGNI3885", "get \"/a\" access signed_in needs fresh, fresh", "fn a() {\n}"),
            ("AGNI3885", "get \"/a\" access signed_in needs strong", "fn a() {\n}"),
            ("AGNI3886", "get \"/a\" access public with body: 104_857_601", "fn a() {\n}"),
            ("AGNI3886", "get \"/a\" access public with seconds: 301", "fn a() {\n}"),
            ("AGNI3886", "get \"/a\" access public with rows: 1001", "fn a() {\n}"),
            ("AGNI3886", "get \"/a\" access public with per_minute: 6001", "fn a() {\n}"),
            ("AGNI3886", "get \"/a\" access public with rows: 0", "fn a() {\n}"),
            ("AGNI3886", "get \"/a\" access public with rows: 5, rows: 6", "fn a() {\n}"),
            ("AGNI3886", "get \"/a\" access public with speed: 5", "fn a() {\n}"),
            ("AGNI3887", "get \"/items/{id}\" access public", "fn a() {\n}"),
            ("AGNI3887", "get \"/items/{id}/{id}\" access public", "fn a(id: Int) {\n}"),
            ("AGNI3887", "get \"/items/{id}?id={id}\" access public", "fn a(id: Int) {\n}"),
            ("AGNI3887", "get \"/items?w={word}\" access public", "fn a() {\n}"),
            ("AGNI3887", "get \"/items/{id}\" access public", "fn a(id: Int header \"X-Id\") {\n}"),
            ("AGNI3888", "get \"/items\" access public", "fn a(id: Int) {\n}"),
            ("AGNI3888", "get \"/items\" access public", "fn a(ids: List<Int>) {\n}"),
            ("AGNI3889", "get \"/items/{id}\" access public", "fn a(id: Int?) {\n}"),
            ("AGNI3889", "get \"/items/{item}\" access public", "fn a(item: Item) {\n}"),
            ("AGNI3889", "get \"/items/{role}\" access public", "fn a(role: Role) {\n}"),
            ("AGNI3889", "get \"/items?ids={ids}\" access public", "fn a(ids: List<Int>) {\n}"),
            ("AGNI3889", "get \"/items\" access public", "fn a(id: Item? header \"X-Item\") {\n}"),
            ("AGNI3889", "get \"/items\" access public", "fn a(id: Text header \"X Item\") {\n}"),
            ("AGNI3889", "get \"/items/{id}\" access public", "fn a(id: Byte) {\n}"),
            ("AGNI3890", "get \"/items\" access public", "fn a(item: Item) {\n}"),
            ("AGNI3890", "delete \"/items\" access public", "fn a(item: Note form) {\n}"),
            ("AGNI3890", "post \"/items\" access public", "fn a(item: Item, note: Note) {\n}"),
            ("AGNI3890", "post \"/items\" access public", "fn a(item: Item form, note: Note) {\n}"),
            ("AGNI3890", "post \"/items\" access public", "fn a(word: Text form) {\n}"),
            ("AGNI3890", "post \"/items\" access public", "fn a(role: Role form) {\n}"),
            ("AGNI3890", "post \"/items\" access public", "fn a(basket: Basket form) {\n}"),
            ("AGNI3891", "get \"/items/{id}\" access public", "fn a<T>(id: T) {\n}"),
            ("AGNI3891", "get \"/items\" access public", "fn a() -> Seq<Int> {\n    yield 1\n}"),
            ("AGNI3891", "get \"/items\" access public", "lemma a()\n    ensures true\n{\n}"),
            ("AGNI3891", "post \"/items\" access public", "fn a(mut item: Item) {\n}"),
            ("AGNI3891", "post \"/items\" access public", "fn a(work: fn(Int) -> Int) {\n}"),
            ("AGNI3891", "get \"/start\" access public", "fn main() {\n}"),
            ("AGNI3080", "get \"/a\" access public", "fn a() {\n}"),
            ("AGNI3894", "", "fn a(note: Note form) {\n}"),
            ("AGNI3894", "", "fn a(word: Text header \"X-Word\") {\n}"),
        ];
        foreach ((string code, string route, string function) in rows)
        {
            string intent = code == "AGNI3080" ? string.Empty : RouteCode.Intent;
            string source = RouteCode.Kinds + intent + route + (route.EndsWith('\n') || route.Length == 0 ? string.Empty : "\n") + function + "\n";
            CheckedFile file = await RouteCode.CheckAsync(source, cancellationToken).ConfigureAwait(false);
            string[] errors = RouteCode.Errors(file.AllDiagnostics);
            Check.True(errors.Length > 0 && errors.All(found => found == code), route + function + ": expected only " + code + "\n" + RouteCode.Shown(file.AllDiagnostics));
        }

        (string Access, string Says)[] advice =
        [
            ("signed_in or Staff", "remove 'Staff' if every"),
            ("Staff or key StockFeed or signed_in or Manager", "remove 'Staff' and 'Manager' if every"),
            ("public or signed_in or Staff", "stands alone"),
        ];
        foreach ((string access, string says) in advice)
        {
            CheckedFile file = await RouteCode.CheckAsync(RouteCode.Kinds + RouteCode.Intent + "get \"/a\" access " + access + "\nfn a() {\n}\n", cancellationToken).ConfigureAwait(false);
            Check.Equal(1, RouteCode.Errors(file.AllDiagnostics).Length, access + "\n" + RouteCode.Shown(file.AllDiagnostics));
            Check.Contains(says, RouteCode.Shown(file.AllDiagnostics));
        }
    }

    [Test]
    private static async Task Good_routes_pass_the_checks(CancellationToken cancellationToken)
    {
        (string Route, string Function)[] rows =
        [
            ("get \"/\" access public", "fn a() {\n}"),
            ("get \"/items/{id}\" access public", "fn a(id: ItemId) -> Text {\n    return \"x\"\n}"),
            ("get \"/items/{id}/parts/{part}\" access signed_in", "fn a(part: Text, id: Int) {\n}"),
            ("get \"/feed\" access signed_in or key StockFeed", "fn a() {\n}"),
            ("get \"/a-b_c.d~e/0x\" access public", "fn a() {\n}"),
            ("get \"/accounts/healthy\" access public", "fn a() {\n}"),
            ("get \"/items?word={word}&sort={order}&page={page}\" access public with rows: 1000", "fn a(word: Text?, order: Sort?, page: Int, paging: PageRequest) {\n}"),
            ("get \"/items/{id}/details\" access public", "fn a(id: Int, language: Text? header \"Accept-Language\", tag: Sort header \"X-Sort\") {\n}"),
            ("get \"/items/keys\" access public", "fn a(first: Secret header \"X-First\", other: Secret? header \"X-Other\") {\n}"),
            ("post \"/items\" access Staff or Manager or key StockFeed with body: 104_857_600, seconds: 300, per_minute: 6000", "fn a(item: Item) {\n}"),
            ("put \"/items/{id}\" access Manager needs fresh", "fn a(id: Int, note: Note form) {\n}"),
            ("delete \"/items/{id}\" access key StockFeed", "async fn a(id: Int, db: Database) {\n}"),
            ("post \"/baskets\" access public", "fn a(basket: Basket) {\n}"),
            ("post \"/flags/{on}/{share}\" access public", "pub fn a(on: Bool, share: Float, owned note: Note) {\n}"),
        ];
        foreach ((string route, string function) in rows)
        {
            string source = RouteCode.Kinds + RouteCode.Intent + route + "\n" + function + "\n";
            CheckedFile file = await RouteCode.CheckAsync(source, cancellationToken).ConfigureAwait(false);
            Check.Equal(0, RouteCode.Errors(file.AllDiagnostics).Length, route + "\n" + RouteCode.Shown(file.AllDiagnostics));
            Check.Equal(1, file.Routes.Count, "one route for " + route);
        }

        string all = RouteCode.Kinds + string.Concat(rows.Select((row, i) =>
            RouteCode.Intent + row.Route + "\n" + row.Function.Replace("fn a", "fn a" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) + "\n\n"));
        CheckedFile together = await RouteCode.CheckAsync(all, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, RouteCode.Errors(together.AllDiagnostics).Length, RouteCode.Shown(together.AllDiagnostics));
        Check.Equal(rows.Length, together.Routes.Count, "all routes together");
    }

    [Test]
    private static async Task Routes_belong_to_web_programs_only(CancellationToken cancellationToken)
    {
        string source = RouteCode.Kinds + RouteCode.Intent + "get \"/a\" access public\nfn a() {\n}\n\n" + RouteCode.Intent + "post \"/b\" access Staff\nfn b(item: Item) {\n}\n";
        CheckedFile plain = await RouteCode.CheckAsync(RouteCode.PlainKinds + source[RouteCode.Kinds.Length..], cancellationToken, web: false).ConfigureAwait(false);
        Check.SameItems(["AGNI3893", "AGNI3893"], RouteCode.Errors(plain.AllDiagnostics), RouteCode.Shown(plain.AllDiagnostics));
        CheckedFile web = await RouteCode.CheckAsync(source, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, RouteCode.Errors(web.AllDiagnostics).Length, RouteCode.Shown(web.AllDiagnostics));
        string folder = RouteCode.Folder("library");
        try
        {
            ProgramInFolder(folder, "kind = \"library\"\nname = \"shop\"\n", source);
            ProcessResult library = await RouteCode.CliAsync(folder, ["check", "main.agni"], cancellationToken).ConfigureAwait(false);
            Check.Equal(1, library.ExitCode, library.Output + library.Error);
            Check.Contains("AGNI3893", library.Output + library.Error);
            ProgramInFolder(folder, "kind = \"library\"\nname = \"shop\"\n[web]\n", source);
            ProcessResult refused = await RouteCode.CliAsync(folder, ["check", "main.agni"], cancellationToken).ConfigureAwait(false);
            Check.Contains("AGNI3780", refused.Output + refused.Error);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task Program_wide_rules_hold_across_modules(CancellationToken cancellationToken)
    {
        (string Name, string[] Files, string[] Errors, string[] Handlers)[] rows =
        [
            ("two-role-choices", ["main.agni", "roles.agni"], ["AGNI3884", "AGNI3994", "AGNI3994"], []),
            ("same-shape", ["main.agni", "roles.agni"], ["AGNI3892"], []),
            ("key-as-role", ["main.agni", "roles.agni"], ["AGNI3884", "AGNI3994", "AGNI3994"], []),
            ("both-good", ["main.agni", "roles.agni"], [], ["main.a", "main.send_account_message", "roles.b"]),
            ("same-role-name", ["main.agni", "roles.agni", "levels.agni"], ["AGNI3884"], []),
            ("own-role-name", ["main.agni", "roles.agni"], ["AGNI3884"], []),
            ("same-shape-with-dotnet", ["main.agni", "shop.agni"], ["AGNI3892", "AGNI3994"], []),
            ("refining-helper", ["main.agni", "simple.agni", "fast.agni"], [], ["fast.f"]),
            ("proof-file", ["main.proof.agni", "main.agni"], ["AGNI3893"], []),
        ];
        foreach (var row in rows)
        {
            string folder = RouteCode.Folder("modules");
            try
            {
                CheckedProgram program = await RouteCode.LoadAsync(folder, Parts(row.Name, row.Files), cancellationToken, entryName: row.Files[0]).ConfigureAwait(false);
                Diagnostic[] all = [.. program.AllDiagnostics];
                Check.SameItems(row.Errors, RouteCode.Errors(all), row.Name + "\n" + RouteCode.Shown(all));
                if (row.Errors is ["AGNI3892"])
                {
                    Diagnostic clash = all.Single(static d => d.Code == "AGNI3892");
                    Check.True(clash.Related.Single().Location.File.Path != clash.Location.File.Path, "the clash points to the other file");
                }

                if (row.Errors.Length == 0)
                {
                    Agni.Core.CoreProgram core = Agni.Core.CoreLowering.Lower(program);
                    Check.SameItems(row.Handlers, core.Handlers, "handlers of " + row.Name);
                    Check.SameItems(Enumerable.Range(0, row.Handlers.Length), core.Routes.Select(static r => r.Shape.Number), "numbers");
                    Check.True(core.Handlers.All(name => core.FindFunction(name)!.IsPublic), "route functions are public in the core form");
                    Agni.Obligations.VerificationReport verified = Agni.Obligations.Verifier.Verify(core, cancellationToken);
                    Check.True(!verified.Promises.Any(p => core.Handlers.Contains(p.Function)), "a route function that is not pub is no twin of a helper with its name");
                }
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Test]
    private static async Task Suggested_changes_leave_the_route_line_above_the_function(CancellationToken cancellationToken)
    {
        string folder = RouteCode.Folder("fixes");
        try
        {
            Dictionary<string, string> files = Parts("refining-fix", ["main.agni", "simple.agni", "fast.agni"]);
            CheckedProgram program = await RouteCode.LoadAsync(folder, files, cancellationToken).ConfigureAwait(false);
            Diagnostic wrong = program.AllDiagnostics.Single(static d => d.Severity == Severity.Error);
            TextEdit edit = wrong.Fixes.Single().Edits.Single();
            string repaired = files["fast.agni"].Insert(edit.Location.Span.Start, edit.Replacement);
            Check.Contains("\nget \"/a/{a}\" access public\npub fn twice(", repaired);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Dictionary<string, string> Parts(string name, string[] files) =>
        files.ToDictionary(static file => file, file => RouteCode.Part("modules", name + " " + file), StringComparer.Ordinal);

    private static void ProgramInFolder(string folder, string project, string source)
    {
        File.WriteAllText(Path.Combine(folder, "agni.toml"), project);
        File.WriteAllText(Path.Combine(folder, "main.agni"), source);
    }
}
