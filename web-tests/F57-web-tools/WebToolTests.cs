using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Emit;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Web.Access;
using Agni.Web.Tests.Accounts;
using Agni.Web.Tests.FilesCalls;
using Agni.Web.Tests.FilesRoutes;
using Agni.Web.Tests.Lines;
using Agni.Web.Tests.Routes;

namespace Agni.Web.Tests.Tools;

internal static class WebToolTests
{
    private const string Secret = "very-hidden-key-41";

    private static readonly string Comment = new('/', 2);

    [Test]
    private static async Task Routes_lists_each_route_on_one_line_and_changes_nothing(CancellationToken cancellationToken)
    {
        using LinesKit kit = await ToolsKit.ShopAsync("tools", "shop", cancellationToken).ConfigureAwait(false);
        string before = await SnapshotAsync(kit.Folder, cancellationToken).ConfigureAwait(false);
        (int code, string output, string error) = await ToolsKit.CliAsync(kit.Folder, ["web", "routes", "main.agni"], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, output + error);
        string[] lines = output.TrimEnd('\n').Split('\n');
        string[] wanted =
        [
            "GET /find?word={word}&most={most} | access public | needs none | with body: 1048576, seconds: 30, rows: no page, per_minute: 60 | inputs word: Word (query), most: Quantity? (query) | answers 200 Int | fails 400, 429, 500, 503 | tables none | labels none | approval waiting",
            "GET /hello | access public | needs none | with body: 1048576, seconds: 30, rows: no page, per_minute: 300 | inputs none | answers 200 Greeting | fails 429, 500, 503 | tables none | labels none | approval waiting",
            "GET /items | access public | needs none | with body: 1048576, seconds: 30, rows: 100, per_minute: 300 | inputs db: Database (handed over), page: PageRequest (query after and rows, both optional) | answers 200 Page<Item> | fails 404 Missing, 503 StorageFailed, 400, 429, 500, 503 | tables item (shared) | labels reads database | approval waiting",
            "POST /items | access Manager or key StockFeed | needs none | with body: 4096, seconds: 30, rows: no page, per_minute: 300 | inputs db: Database (handed over), item: NewItem (body) | answers 200 Int | fails 404 Missing, 503 StorageFailed, 400, 401, 403, 413, 415, 429, 500, 503 | tables item (shared) | labels changes database | approval not needed",
            "DELETE /items/{id} | access Manager | needs fresh | with body: 1048576, seconds: 30, rows: no page, per_minute: 300 | inputs db: Database (handed over), id: Int (path) | answers 200 Int | fails 404 Missing, 503 StorageFailed, 400, 401, 403, 429, 500, 503 | tables item (shared) | labels changes database | approval not needed",
            "GET /items/{id} | access public | needs none | with body: 1048576, seconds: 30, rows: no page, per_minute: 300 | inputs db: Database (handed over), id: Int (path) | answers 200 Item | fails 404 Missing, 503 StorageFailed, 400, 429, 500, 503 | tables item (shared) | labels reads database | approval waiting",
            "GET /orders | access signed_in | needs none | with body: 1048576, seconds: 30, rows: no page, per_minute: 300 | inputs db: Database (handed over) | answers 200 List<Order> | fails 404 Missing, 503 StorageFailed, 401, 429, 500, 503 | tables orders (owned) | labels reads database | approval not needed",
        ];
        Check.Equal(string.Join('\n', wanted), string.Join('\n', lines), "one line per route, sorted by address");

        (int jsonCode, string json, _) = await ToolsKit.CliAsync(kit.Folder, ["web", "routes", "main.agni", "--json"], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, jsonCode, json);
        using (JsonDocument document = JsonDocument.Parse(json))
        {
            JsonElement[] routes = [.. document.RootElement.GetProperty("routes").EnumerateArray()];
            Check.Equal(wanted.Length, routes.Length, json);
            (int At, string Field, string Shows)[] fields =
            [
                (0, "address", "\"/find?word={word}&most={most}\""),
                (0, "inputs", "{\"name\":\"most\",\"from\":\"query\",\"type\":\"Quantity\",\"required\":false}"),
                (2, "limits", "{\"body\":1048576,\"seconds\":30,\"rows\":100,\"perMinute\":300}"),
                (2, "tables", "[{\"table\":\"item\",\"line\":\"shared\"}]"),
                (3, "access", "[\"Manager\",\"key StockFeed\"]"),
                (3, "waitsForApproval", "false"),
                (4, "needs", "[\"fresh\"]"),
                (4, "labels", "[\"changes database\"]"),
                (5, "failures", "{\"status\":404,\"case\":\"Missing\",\"text\":\"There is no such item\"}"),
                (5, "function", "\"get_item\""),
                (6, "tables", "[{\"table\":\"orders\",\"line\":\"owned\"}]"),
                (1, "waitsForApproval", "true"),
            ];
            foreach (var field in fields)
            {
                Check.Contains(field.Shows, routes[field.At].GetProperty(field.Field).GetRawText().Replace("\\u0026", "&", StringComparison.Ordinal));
            }
        }

        await kit.WriteAsync(LinesKit.Changed(ToolsKit.Parts("tools", "shop"), ("main.agni", "with per_minute: 60", "with per_minute: 30")), cancellationToken).ConfigureAwait(false);
        (_, string changed, _) = await ToolsKit.CliAsync(kit.Folder, ["web", "routes", "main.agni"], cancellationToken).ConfigureAwait(false);
        string[] after = changed.TrimEnd('\n').Split('\n');
        Check.Equal(wanted.Length, after.Length, changed);
        Check.Equal(1, after.Where((line, at) => line != wanted[at]).Count(), "one changed route changes one line:\n" + changed);
        Check.Contains("per_minute: 30 |", after[0]);
        await kit.WriteAsync(LinesKit.Changed(ToolsKit.Parts("tools", "shop"), ("main.agni", "where customer_id = $owner order", "order")), cancellationToken).ConfigureAwait(false);
        (int unowned, string unownedOutput, string unownedError) = await ToolsKit.CliAsync(kit.Folder, ["web", "routes", "main.agni"], cancellationToken).ConfigureAwait(false);
        Check.Equal(1, unowned, unownedOutput);
        Check.Contains("AGNI3860", unownedError);
        await kit.WriteAsync(ToolsKit.Parts("tools", "shop"), cancellationToken).ConfigureAwait(false);
        string approvals = Path.Combine(kit.Folder, "main.baseline.json");
        await File.WriteAllTextAsync(approvals, "{", cancellationToken).ConfigureAwait(false);
        (_, string damaged, _) = await ToolsKit.CliAsync(kit.Folder, ["web", "routes", "main.agni"], cancellationToken).ConfigureAwait(false);
        File.Delete(approvals);
        Check.DoesNotContain("approval given", damaged);
        Check.Equal(before, await SnapshotAsync(kit.Folder, cancellationToken).ConfigureAwait(false), "agni web routes changes no file");

        (string[] Arguments, int Code, string Says)[] wrong =
        [
            (["web"], 2, "Write agni web routes, check, describe, tables, first-account or restart-phone"),
            (["web", "routes"], 2, "Write agni web routes"),
            (["web", "list", "main.agni"], 2, "Write agni web routes"),
            (["web", "routes", "main.agni", "--out", "x.json"], 2, "--out and --compare belong to agni web describe"),
            (["web", "describe", "main.agni", "--out", "x.txt"], 2, "--out names a .json file"),
            (["web", "routes", "missing.agni"], 2, "missing.agni"),
        ];
        foreach (var row in wrong)
        {
            (int wrongCode, string wrongOutput, string wrongError) = await ToolsKit.CliAsync(kit.Folder, row.Arguments, cancellationToken).ConfigureAwait(false);
            Check.Equal(row.Code, wrongCode, string.Join(' ', row.Arguments) + "\n" + wrongOutput + wrongError);
            Check.Contains(row.Says, wrongOutput + wrongError);
        }

        string plain = RouteCode.Folder("plain");
        await File.WriteAllTextAsync(Path.Combine(plain, "agni.toml"), "name = \"plain\"\n", cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(plain, "main.agni"), "fn main() {\n    print(\"hi\")\n}\n", cancellationToken).ConfigureAwait(false);
        (int plainCode, _, string plainError) = await ToolsKit.CliAsync(plain, ["web", "routes", "main.agni"], cancellationToken).ConfigureAwait(false);
        Directory.Delete(plain, recursive: true);
        Check.Equal(1, plainCode, plainError);
        Check.Contains("[web] part", plainError);

        string files = await FilesShopAsync(cancellationToken).ConfigureAwait(false);
        (int filesCode, string filesOutput, string filesError) = await ToolsKit.CliAsync(files, ["web", "routes", "main.agni"], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, filesCode, filesOutput + filesError);
        string[] listed = filesOutput.TrimEnd('\n').Split('\n');
        Check.Equal(13, listed.Length, filesOutput);
        (string Address, string Shows)[] kinds =
        [
            ("STATIC /app", "STATIC /app | access public | folder site | files 3 | approval waiting"),
            ("STATIC /staff", "STATIC /staff | access signed_in | folder private | files 1 | approval not needed"),
            ("POST /thanks", " | answers 303 Redirect | fails 403, 429, 500, 503 |"),
            ("GET /help", " | answers 303 RedirectOut | fails 429, 500, 503 |"),
            ("GET /photos/{name}", " | answers 200 Download | fails 400, 429, 500, 503 |"),
            ("POST /items/{id}/drawing", "photo: Upload (picture body), files: Files (handed over) | answers 200 Text | fails 422 Refused, 400, 403, 413, 415, 429, 500, 503 |"),
        ];
        foreach (var row in kinds)
        {
            Check.Contains(row.Shows, listed.Single(line => line.StartsWith(row.Address + " |", StringComparison.Ordinal)));
        }

        string[] addresses = [.. listed.Select(static line => line.Split(' ')[1].Split('?')[0])];
        Check.Equal(string.Join(' ', addresses.Order(StringComparer.Ordinal)), string.Join(' ', addresses), "static lines stand in the same order");
        (_, string filesJson, _) = await ToolsKit.CliAsync(files, ["web", "routes", "main.agni", "--json"], cancellationToken).ConfigureAwait(false);
        using JsonDocument listedJson = JsonDocument.Parse(filesJson);
        Check.Contains("{\"address\":\"/app\",\"file\":\"main.agni\",\"line\":12,\"access\":[\"public\"],\"folder\":\"site\",\"files\":3,\"public\":true,\"waitsForApproval\":true}",
            listedJson.RootElement.GetProperty("staticLines").GetRawText());
        Directory.Delete(files, recursive: true);
    }

    [Test]
    private static async Task Check_tests_the_installation_and_names_every_problem_at_once(CancellationToken cancellationToken)
    {
        using LinesKit kit = await ToolsKit.ShopAsync("tools", "shop", cancellationToken, AccessTables.Script(AccessDatabase.Sqlite)).ConfigureAwait(false);
        int port = FreePort();
        using RSA key = RSA.Create(2048);
        string fresh = await CertificateAsync(kit.Folder, "fresh", key, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), cancellationToken).ConfigureAwait(false);
        string old = await CertificateAsync(kit.Folder, "old", key, DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-2), cancellationToken).ConfigureAwait(false);
        string keyFile = Path.Combine(kit.Folder, "site.key");
        await File.WriteAllTextAsync(keyFile, key.ExportPkcs8PrivateKeyPem(), cancellationToken).ConfigureAwait(false);
        Dictionary<string, string?> Good() => new(StringComparer.Ordinal)
        {
            ["DATABASE_URL"] = "sqlite:" + kit.Database,
            ["MAIL_KEY"] = Secret,
            ["SHOP_NAME"] = "Tea and cake",
            ["WEB_SITE_NAMES"] = null,
            ["WEB_LISTEN"] = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture),
            ["WEB_CERTIFICATE"] = null,
            ["WEB_CERTIFICATE_KEY"] = null,
            ["WEB_TRUSTED_PROXIES"] = null,
            ["WEB_FILES"] = null,
            ["WEB_ACCOUNTS_KEY"] = AccountsKit.Key,
        };
        Dictionary<string, string?> With(params (string Name, string? Value)[] changes)
        {
            Dictionary<string, string?> made = Good();
            foreach ((string name, string? value) in changes)
            {
                made[name] = value;
            }

            return made;
        }

        string listen = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
        using var held = new TcpListener(IPAddress.Loopback, 0);
        held.Start();
        string busy = "127.0.0.1:" + ((IPEndPoint)held.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
        (string What, Dictionary<string, string?> Settings, int Code, string[] Says)[] rows =
        [
            ("all good", Good(), 0, ["ok      WEB_ settings", "ok      certificate", "ok      listen addresses", "ok      program settings", "ok      database", "ok      .NET 11", "ok      login", "The installation is ready; nothing was started or changed."]),
            ("a good certificate", With(("WEB_CERTIFICATE", fresh), ("WEB_CERTIFICATE_KEY", keyFile)), 0, ["ok      certificate"]),
            ("everything wrong at once", With(("MAIL_KEY", null), ("SHOP_NAME", "two\nlines"), ("WEB_LISTEN", "everywhere"), ("WEB_FILES", "not/full"), ("DATABASE_URL", null), ("WEB_ACCOUNTS_KEY", null)), 1,
                ["problem WEB_ settings", "  WEB_LISTEN: wanted the addresses to listen on", "  WEB_FILES: wanted the full path of an existing folder", "problem program settings", "  MAIL_KEY: wanted a Secret; it is missing", "  SHOP_NAME: wanted", "problem database", "  DATABASE_URL: missing", "problem login", "  WEB_ACCOUNTS_KEY: wanted the secret key of the login, 64 hex letters, for example from `openssl rand -hex 32`; it is missing", "6 problems; nothing was started or changed."]),
            ("a wrong key of the login is not shown", With(("WEB_ACCOUNTS_KEY", Secret)), 1, ["problem login", "it has another form", "1 problem;"]),
            ("another key than the people were kept with", With(("WEB_ACCOUNTS_KEY", new string('a', 64))), 1, ["problem login", "  WEB_ACCOUNTS_KEY: the people in this database were kept with another secret key", "1 problem;"]),
            ("a wrong secret is not shown", With(("MAIL_KEY", Secret + "\nmore")), 1, ["  MAIL_KEY: wanted a Secret"]),
            ("an old certificate", With(("WEB_CERTIFICATE", old), ("WEB_CERTIFICATE_KEY", keyFile)), 1, ["problem certificate", "  WEB_CERTIFICATE: the certificate ran out on " + DateTimeOffset.UtcNow.AddDays(-2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)]),
            ("a certificate for another site", With(("WEB_CERTIFICATE", fresh), ("WEB_CERTIFICATE_KEY", keyFile), ("WEB_SITE_NAMES", "shop.example.com")), 1, ["  WEB_CERTIFICATE: the certificate is not made for the name in WEB_SITE_NAMES"]),
            ("a password in the database address", With(("DATABASE_URL", "postgresql:" + FileRouteKit.Slashes + "shop:" + Secret + "@127.0.0.1:1/shop")), 1, ["  DATABASE_URL: the database cannot be opened ("]),
            ("a certificate that is not there", With(("WEB_CERTIFICATE", Path.Combine(kit.Folder, "none.pem")), ("WEB_CERTIFICATE_KEY", keyFile)), 1, ["  WEB_CERTIFICATE: wanted the full path of the HTTPS certificate file", "  WEB_CERTIFICATE: the file cannot be read"]),
            ("an address in use", With(("WEB_LISTEN", listen + "," + busy)), 1, ["problem listen addresses", "  WEB_LISTEN: address 2 cannot be listened on: another program uses it"]),
            ("a database that cannot be opened", With(("DATABASE_URL", "sqlite:" + kit.Folder)), 1, ["  DATABASE_URL: the database cannot be opened ("]),
        ];
        await using (SqlAccessStore store = await SqlAccessStore.OpenAsync(AccessDatabase.Sqlite, RealSqlite.Factory, "Data Source=" + kit.Database, TimeProvider.System, background: false, cancellationToken).ConfigureAwait(false))
        {
            Check.True(await new AccessLogin(store, TimeProvider.System, Convert.FromHexString(AccountsKit.Key)).HoldsItsKeyAsync(cancellationToken).ConfigureAwait(false), "the database is used with its key");
        }

        foreach (var row in rows)
        {
            (int code, string output, string error) = await ToolsKit.CliAsync(kit.Folder, ["web", "check", "main.agni"], cancellationToken, row.Settings).ConfigureAwait(false);
            Check.Equal(row.Code, code, row.What + "\n" + output + error);
            foreach (string says in row.Says)
            {
                Check.Contains(says, output);
            }

            Check.DoesNotContain(Secret, output + error);
            Check.DoesNotContain("Tea and cake", output + error);
        }

        string files = await FilesShopAsync(cancellationToken).ConfigureAwait(false);
        string kept = Directory.CreateDirectory(Path.Combine(files, "kept")).FullName;
        (int unready, string wants, _) = await ToolsKit.CliAsync(files, ["web", "check", "main.agni"], cancellationToken, Good()).ConfigureAwait(false);
        Check.Equal(1, unready, wants);
        Check.Contains("  WEB_FILES: wanted the full path of an existing folder for the files of the server; it is missing, and it is needed because a route of this program asks for files: Files\n", wants);
        Check.Contains("problem static files\n  static files: the program is not built in bin; run agni build\n", wants);
        CompileResult built = await AgniCompiler.CompileAsync(s_filesShop, Path.Combine(files, "main.agni"), Path.Combine(files, "bin"), FileRouteKit.Profile(files),
            new CompileOptions { RuntimeLibraryPath = typeof(CheckedInt).Assembly.Location }, FileRouteKit.Root, cancellationToken).ConfigureAwait(false);
        Check.True(built.Succeeded, string.Join('\n', built.Problems));
        string copy = Path.Combine(files, "bin", "main.files", Convert.ToHexStringLower(SHA256.HashData("0123456789"u8)));
        (string What, Action Change, int Code, string Says)[] copies =
        [
            ("all copies are there", static () => { }, 0, "ok      static files\n"),
            ("a changed copy", () => File.WriteAllText(copy, "012345678X"), 1, "  static files: the built copy of /app/notes.txt is missing or changed; run agni build\n"),
            ("a missing copy", () => File.Delete(copy), 1, "  static files: the built copy of /app/notes.txt is missing or changed; run agni build\n"),
        ];
        foreach (var row in copies)
        {
            row.Change();
            (int copyCode, string copyOutput, string copyError) = await ToolsKit.CliAsync(files, ["web", "check", "main.agni"], cancellationToken, With(("WEB_FILES", kept))).ConfigureAwait(false);
            Check.Equal(row.Code, copyCode, row.What + "\n" + copyOutput + copyError);
            Check.Contains(row.Says, copyOutput);
        }

        Directory.Delete(files, recursive: true);
        held.Stop();
        await RealSqlite.RunAsync(kit.Database, cancellationToken, "drop view order_view", "drop table order_line", "alter table notes rename column text to body").ConfigureAwait(false);
        (int dropped, string missing, _) = await ToolsKit.CliAsync(kit.Folder, ["web", "check", "main.agni", "--json"], cancellationToken, Good()).ConfigureAwait(false);
        Check.Equal(1, dropped, missing);
        using JsonDocument json = JsonDocument.Parse(missing);
        string[] problems = [.. json.RootElement.GetProperty("problems").EnumerateArray().Select(static p => p.GetString()!)];
        Check.Equal(
            "database: the table 'notes' has no column 'text' any more\ndatabase: the table 'order_line' that agni.database.json saved is missing\ndatabase: the table 'order_view' that agni.database.json saved is missing",
            string.Join('\n', problems), missing);
        Check.Equal("false", json.RootElement.GetProperty("checks").EnumerateArray().Single(static c => c.GetProperty("subject").GetString() == "database").GetProperty("ok").GetRawText(), missing);
        Check.Equal("web check", json.RootElement.GetProperty("command").GetString(), missing);
        await RealSqlite.RunAsync(kit.Database, cancellationToken, "drop table agni_sessions").ConfigureAwait(false);
        (int loginCode, string noLogin, _) = await ToolsKit.CliAsync(kit.Folder, ["web", "check", "main.agni"], cancellationToken, Good()).ConfigureAwait(false);
        Check.Equal(1, loginCode, noLogin);
        Check.Contains("problem login\n  database: The login tables in the SQLite database are not ready: missing table agni_sessions.", noLogin);
        Check.Contains("agni web tables", noLogin);
    }

    [Test]
    private static async Task Describe_writes_a_valid_steady_OpenAPI_file_and_lists_what_it_cannot_hold(CancellationToken cancellationToken)
    {
        using LinesKit kit = await ToolsKit.ShopAsync("tools", "shop", cancellationToken).ConfigureAwait(false);
        (int code, string output, string error) = await ToolsKit.CliAsync(kit.Folder, ["web", "describe", "main.agni"], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, output + error);
        string written = Path.Combine(kit.Folder, "main.openapi.json");
        string first = await File.ReadAllTextAsync(written, cancellationToken).ConfigureAwait(false);
        (int again, _, _) = await ToolsKit.CliAsync(kit.Folder, ["web", "describe", "main.agni", "--out", "copy/other.json"], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, again, "a second describe");
        Check.Equal(first, await File.ReadAllTextAsync(Path.Combine(kit.Folder, "copy", "other.json"), cancellationToken).ConfigureAwait(false), "the same program gives the same file");
        Check.DoesNotContain("\r", first);

        JsonNode document = JsonNode.Parse(first)!;
        Check.Equal(string.Empty, string.Join('\n', OpenApiRules.Problems(document)), "the file follows the OpenAPI 3.1 rules");
        (Action<JsonNode> Spoil, string Says)[] spoiled =
        [
            (static d => d["openapi"] = "3.0.3", "openapi must be a 3.1 version text"),
            (static d => d["paths"]!["/items/{id}"]!["get"]!["responses"]!["404"]!.AsObject().Remove("description"), "a response needs a description"),
            (static d => d["paths"]!["/items/{id}"]!["get"]!["parameters"]![0]!["required"] = false, "the path parameter id must be required"),
            (static d => d["paths"]!["/items"]!["post"]!["requestBody"]!["content"]!["application/json"]!["schema"]!["$ref"] = "#/components/schemas/Nothing", "finds no schema"),
            (static d => d["paths"]!["/hello"]!["get"]!["operationId"] = "find", "the operationId find is used twice"),
            (static d => d["components"]!["schemas"]!["NewItem"]!["required"]!.AsArray().Add("price"), "required names price, which is not a property"),
            (static d => d["paths"]!["/find"]!["get"]!["parameters"]![0]!["schema"]!["minLength"] = 30, "minLength is above maxLength"),
            (static d => d["paths"]!["/hello"]!["get"]!["deprecatedd"] = true, "deprecatedd is not a field OpenAPI 3.1 knows here"),
        ];
        foreach (var row in spoiled)
        {
            JsonNode copy = JsonNode.Parse(first)!;
            row.Spoil(copy);
            Check.Contains(row.Says, string.Join('\n', OpenApiRules.Problems(copy)));
        }

        (string Pointer, string Shows)[] facts =
        [
            ("info", "{\"title\":\"shop\",\"version\":\"1.0.0\"}"),
            ("paths./find.get.parameters", "{\"name\":\"word\",\"in\":\"query\",\"required\":true,\"schema\":{\"type\":\"string\",\"minLength\":2,\"maxLength\":20,\"x-agni-type\":\"Word\"}}"),
            ("paths./find.get.parameters", "{\"name\":\"most\",\"in\":\"query\",\"required\":false,\"schema\":{\"type\":\"integer\",\"format\":\"int64\",\"minimum\":1,\"maximum\":100,\"x-agni-type\":\"Quantity\"}}"),
            ("paths./items.get.parameters", "{\"name\":\"rows\",\"in\":\"query\",\"required\":false,\"schema\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":100,\"default\":50}}"),
            ("paths./items.get.responses.200.content", "{\"application/json\":{\"schema\":{\"$ref\":\"#/components/schemas/Page_Item\"}}}"),
            ("paths./items.post.requestBody", "{\"required\":true,\"content\":{\"application/json\":{\"schema\":{\"$ref\":\"#/components/schemas/NewItem\"}}}}"),
            ("paths./items.post.x-agni-access", "[\"Manager\",\"key StockFeed\"]"),
            ("paths./items.post.x-agni-limits", "{\"body\":4096,\"seconds\":30,\"per_minute\":300}"),
            ("paths./items/{id}.get.responses.404", "\"description\":\"There is no such item\""),
            ("paths./items/{id}.get.responses.404", "\"x-agni-kinds\":[\"about:blank#missing\"]"),
            ("paths./items/{id}.get.responses.503.description", "\"The shop could not reach its items; The request took too long\""),
            ("paths./items/{id}.get.security", "[]"),
            ("paths./items/{id}.delete.x-agni-needs", "[\"fresh\"]"),
            ("paths./orders.get.responses.401.description", "\"Please sign in\""),
            ("components.schemas.NewItem", "\"count\":{\"type\":\"integer\",\"format\":\"int64\",\"minimum\":1,\"maximum\":100,\"x-agni-type\":\"Quantity\"}"),
            ("components.schemas.NewItem", "\"required\":[\"name\",\"count\"],\"additionalProperties\":false"),
            ("components.schemas.Page_Item", "\"next\":{\"anyOf\":[{\"type\":\"integer\""),
            ("components.schemas.Page_Item", "\"required\":[\"items\"]"),
        ];
        Check.DoesNotContain("\r", first);
        foreach (var fact in facts)
        {
            JsonNode? found = document;
            foreach (string piece in fact.Pointer.Split('.'))
            {
                found = found?[piece];
            }

            Check.Contains(fact.Shows, found?.ToJsonString() ?? "(nothing at " + fact.Pointer + ")");
        }

        Check.True(document["paths"]!["/orders"]!["get"]!["security"] is null, "a route that is not public does not claim to need no security");
        string[] rules =
        [
            "Wrote main.openapi.json with 7 routes (OpenAPI 3.1.0).",
            "Rules OpenAPI cannot hold, kept by the server:",
            "  GET /find: at most 60 requests a minute, an answer within 30 seconds",
            "  GET /items: after: a marker that only an earlier answer of this route gave",
            "  POST /items: who may call: Manager or key StockFeed",
            "  POST /items: a body of at most 4096 bytes",
            "  POST /items: requires item.count <= 50",
            "  DELETE /items/{id}: who may call: Manager, needs fresh",
            "  GET /orders: who may call: signed_in",
            "  GET /orders: only the rows of 'orders' that belong to the person asking",
            "  sign-in: people sign in at the addresses below /account, which the framework answers and this file leaves out; while an account is being guessed at, a new browser first solves a puzzle there, with GET /account/puzzle.js",
        ];
        foreach (string rule in rules)
        {
            Check.Contains(rule + "\n", output.Replace(kit.Folder.Replace(Path.DirectorySeparatorChar, '/') + "/", string.Empty, StringComparison.Ordinal));
        }

        (int jsonCode, string json, _) = await ToolsKit.CliAsync(kit.Folder, ["web", "describe", "main.agni", "--json"], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, jsonCode, json);
        Check.Contains("\"routes\":7", json);
        Check.Contains("\"rulesOpenApiCannotHold\":[", json);
        Check.Equal(first, await File.ReadAllTextAsync(written, cancellationToken).ConfigureAwait(false), "describe with --json writes the same file");

        string shapes = RouteCode.Folder("shapes");
        await File.WriteAllTextAsync(Path.Combine(shapes, "agni.toml"), "name = \"shapes\"\n\n[web]\n", cancellationToken).ConfigureAwait(false);
        foreach ((string name, string text) in ToolsKit.Parts("tools", "shapes"))
        {
            await File.WriteAllTextAsync(Path.Combine(shapes, name), text, cancellationToken).ConfigureAwait(false);
        }

        (int shapesCode, string shapesOutput, string shapesError) = await ToolsKit.CliAsync(shapes, ["web", "describe", "main.agni"], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, shapesCode, shapesOutput + shapesError);
        JsonNode shaped = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(shapes, "main.openapi.json"), cancellationToken).ConfigureAwait(false))!;
        Directory.Delete(shapes, recursive: true);
        Check.Equal(string.Empty, string.Join('\n', OpenApiRules.Problems(shaped)), "the file follows the OpenAPI 3.1 rules");
        Check.Equal("/a/{name}/b/{id} /p /t /z", string.Join(' ', shaped["paths"]!.AsObject().Select(static pair => pair.Key)), "one path for each address shape");
        Check.Equal("name id", string.Join(' ', shaped["paths"]!["/a/{name}/b/{id}"]!["delete"]!["parameters"]!.AsArray().Select(static p => p!["name"]!.GetValue<string>())), "the names of the shared path");
        Check.Contains("\"text/plain\"", shaped["paths"]!["/t"]!["get"]!["responses"]!["200"]!.ToJsonString());
        Check.Contains("schemas/Problem_2", shaped["paths"]!["/p"]!["get"]!["responses"]!["200"]!.ToJsonString());
        Check.Contains("schemas/Item_2", shaped["paths"]!["/z"]!["get"]!["responses"]!["200"]!.ToJsonString());
        Check.Contains("\"size\"", shaped["components"]!["schemas"]!["Item_2"]!.ToJsonString());

        string files = await FilesShopAsync(cancellationToken).ConfigureAwait(false);
        (int filesCode, string filesOutput, string filesError) = await ToolsKit.CliAsync(files, ["web", "describe", "main.agni"], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, filesCode, filesOutput + filesError);
        Check.Contains("  STATIC /app: files served by their exact address, for public\n", filesOutput);
        JsonNode sending = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(files, "main.openapi.json"), cancellationToken).ConfigureAwait(false))!;
        Directory.Delete(files, recursive: true);
        Check.Equal(string.Empty, string.Join('\n', OpenApiRules.Problems(sending)), "the file follows the OpenAPI 3.1 rules");
        Check.Equal("[{\"address\":\"/app\",\"access\":[\"public\"]},{\"address\":\"/staff\",\"access\":[\"signed_in\"]}]", sending["x-agni-static"]!.ToJsonString());
        Check.Equal("{\"required\":true,\"content\":{\"image/jpeg\":{},\"image/png\":{}}}", sending["paths"]!["/items/{id}/photo"]!["post"]!["requestBody"]!.ToJsonString());
        Check.Equal("{\"required\":true,\"content\":{\"image/png\":{}}}", sending["paths"]!["/items/{id}/drawing"]!["post"]!["requestBody"]!.ToJsonString());

        await using FileRouteKit served = await FileRouteKit.CompileAsync("served", FileRouteKit.Sample("shop"), cancellationToken).ConfigureAwait(false);
        await served.StartAsync(cancellationToken).ConfigureAwait(false);
        const string Png = "image/png";
        (_, string shown) = await served.AskAsync("POST", "/items/3/photo", cancellationToken, ImageSamples.Png(), Png).ConfigureAwait(false);
        string keptName = shown[(shown.LastIndexOf('\n') + 1)..].Split(' ')[0];
        var part = new Dictionary<string, string> { ["Range"] = "bytes=0-1" };
        (string What, string Method, string Template, string Address, byte[]? Body, string? Type, Dictionary<string, string>? Headers, int Status)[] asked =
        [
            ("a redirect", "POST", "/thanks", "/thanks", null, null, null, 303),
            ("a redirect to another site", "GET", "/help", "/help", null, null, null, 303),
            ("a download", "GET", "/photos/{name}", "/photos/" + keptName, null, null, null, 200),
            ("a part of a download is the whole file", "GET", "/photos/{name}", "/photos/" + keptName, null, null, part, 200),
            ("a download that did not change is sent again", "GET", "/photos/{name}", "/photos/" + keptName, null, null, new() { ["If-None-Match"] = "*" }, 200),
            ("an upload", "POST", "/items/{id}/photo", "/items/3/photo", ImageSamples.Png(), Png, null, 200),
            ("an upload that is too large", "POST", "/items/{id}/photo", "/items/3/photo", new byte[2_100_000], Png, null, 413),
            ("an upload that is no picture", "POST", "/items/{id}/photo", "/items/3/photo", "{}"u8.ToArray(), "application/json", null, 415),
        ];
        foreach (var row in asked)
        {
            (int status, string answer) = await served.AskAsync(row.Method, row.Address, cancellationToken, row.Body, row.Type, row.Headers).ConfigureAwait(false);
            Check.Equal(row.Status, status, row.What + "\n" + answer);
            JsonNode responses = sending["paths"]![row.Template]![row.Method.ToLowerInvariant()]!["responses"]!;
            JsonNode response = responses[status.ToString(CultureInfo.InvariantCulture)] ?? throw new CheckFailedException(row.What + " is not described: " + responses.ToJsonString());
            foreach (string header in new[] { "Location", "Content-Disposition" })
            {
                Check.Equal(answer.Contains(header + ": ", StringComparison.Ordinal), response["headers"]?[header] is not null, row.What + ": " + header);
            }

            string? media = answer.Split('\n').FirstOrDefault(static line => line.StartsWith("Content-Type: ", StringComparison.Ordinal))?["Content-Type: ".Length..].Split(';')[0].Trim();
            Check.Equal(media ?? "none", (response["content"] as JsonObject)?.Single().Key ?? "none", row.What);
            Check.True(responses["206"] is null && responses["304"] is null && responses["416"] is null, row.What);
        }
    }

    [Test]
    private static async Task Compare_names_breaking_and_harmless_changes(CancellationToken cancellationToken)
    {
        using LinesKit kit = await ToolsKit.ShopAsync("tools", "shop", cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<string, string> shop = ToolsKit.Parts("tools", "shop");
        (int code, string output, string error) = await ToolsKit.CliAsync(kit.Folder, ["web", "describe", "main.agni", "--out", "old.json"], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, output + error);
        const string Hello = "get \"/hello\" access public\nfn hello() -> Greeting {";
        (string What, (string File, string Old, string New)[] Changes, int Code, string[] Says)[] rows =
        [
            ("nothing changed", [], 0, ["No changes against the older file."]),
            ("a removed route", [("main.agni", Comment + " Counts the items that have a word.\nget \"/find?word={word}&most={most}\" access public with per_minute: 60\nfn find(word: Word, most: Quantity?) -> Int {\n    return word.length\n}\n", string.Empty)], 1,
                ["  breaking: GET /find: the route is removed", "1 breaking change."]),
            ("a new required input", [("main.agni", "most: Quantity?) -> Int", "most: Quantity) -> Int")], 1, ["  breaking: GET /find: the input query most is required now"]),
            ("a new optional input", [("main.agni", Hello, "get \"/hello?name={name}\" access public\nfn hello(name: Text?) -> Greeting {")], 0, ["  harmless: GET /hello: a new optional input, query name"]),
            ("a narrower range", [("main.agni", "value <= 100", "value <= 50")], 1,
                ["  breaking: GET /find: query most has a narrower range: maximum 50", "  breaking: POST /items: body.count has a narrower range: maximum 50", "2 breaking changes."]),
            ("a wider range", [("main.agni", "value.length <= 20", "value.length <= 40")], 0, ["  harmless: GET /find: query word has a wider range: maxLength 40", "  harmless: POST /items: body.name has a wider range: maxLength 40"]),
            ("fewer rows on a page", [("main.agni", "with rows: 100", "with rows: 20")], 1, ["  breaking: GET /items: query rows has a narrower range: maximum 20"]),
            ("a removed answer field", [("main.agni", "    shop: Text\n}", "}"), ("main.agni", ", shop: \"tea\")", ")")], 1, ["  breaking: GET /hello: the answer field answer.shop is removed"]),
            ("a changed answer field", [("main.agni", "    shop: Text\n}", "    shop: Int\n}"), ("main.agni", ", shop: \"tea\")", ", shop: 1)")], 1, ["  breaking: GET /hello: answer.shop changed from string to integer (int64)"]),
            ("an answer field that may be missing", [("main.agni", "    shop: Text\n}", "    shop: Text?\n}"), ("main.agni", ", shop: \"tea\")", ", shop: None)")], 1, ["  breaking: GET /hello: the answer field answer.shop may be missing now"]),
            ("a new answer field", [("main.agni", "    shop: Text\n}", "    shop: Text\n    open: Bool\n}"), ("main.agni", ", shop: \"tea\")", ", shop: \"tea\", open: true)")], 0, ["  harmless: GET /hello: a new answer field answer.open"]),
            ("a stricter access", [("main.agni", "get \"/hello\" access public", "get \"/hello\" access signed_in")], 1,
                ["  breaking: GET /hello: stricter access: not public any more, now signed_in", "  harmless: GET /hello: a new failure 401"]),
            ("a role that may not call any more", [("main.agni", "access Manager or key StockFeed", "access Manager")], 1, ["  breaking: POST /items: stricter access: key StockFeed may not call any more"]),
            ("a looser access", [("main.agni", "delete \"/items/{id}\" access Manager needs fresh", "delete \"/items/{id}\" access Manager or Staff needs fresh")], 0, ["  harmless: DELETE /items/{}: looser access: Staff may call now"]),
            ("everybody may call now", [("main.agni", "get \"/orders\" access signed_in\nasync fn my_orders(db: Database) -> Result<List<Order>, ShopProblem> {\n    return Ok(await db.read(sql\"select id, total from orders where customer_id = $owner order by id\", most: 100)?)", "get \"/orders\" access public\nasync fn my_orders(db: Database) -> Result<List<Order>, ShopProblem> {\n    return Ok([])")], 0, ["  harmless: GET /orders: looser access: public now"]),
            ("a key may call too", [("main.agni", "get \"/orders\" access signed_in", "get \"/orders\" access signed_in or key StockFeed"), ("main.agni", "Ok(await db.read(sql\"select id, total from orders where customer_id = $owner order by id\", most: 100)?)", "Ok([])")], 0, ["  harmless: GET /orders: looser access: key StockFeed may call now", "  harmless: GET /orders: a rule is gone: only the rows of 'orders' that belong to the person asking"]),
            ("a failure with another status", [("main.agni", "Missing status 404", "Missing status 410")], 1, ["  breaking: GET /items/{}: the failure about:blank#missing has status 410 now instead of 404"]),
            ("a stricter promise", [("main.agni", "requires item.count <= 50", "requires item.count <= 40")], 1, ["  breaking: POST /items: a new rule: requires item.count <= 40"]),
            ("a rule OpenAPI cannot hold", [("main.agni", "value <= 100", "value <= 100 and value % 2 == 0")], 1, ["  breaking: GET /find: query most has a new rule: where value >= 1 and value <= 100 and value % 2 == 0"]),
            ("a text that is a choice now", [("main.agni", "word: Word, most: Quantity?) -> Int {\n    return word.length", "word: Feed, most: Quantity?) -> Int {\n    return 1")], 1, ["  breaking: GET /find: query word only holds StockFeed now"]),
            ("a wider answer", [("main.agni", "    shop: Text\n}", "    shop: Text\n    most: Quantity\n}"), ("main.agni", ", shop: \"tea\")", ", shop: \"tea\", most: 1)")], 0, ["  harmless: GET /hello: a new answer field answer.most"]),
            ("an answer that is a plain text now", [("main.agni", "fn hello() -> Greeting {\n    return Greeting(text: \"hello\", shop: \"tea\")", "fn hello() -> Text {\n    return \"hello\"")], 1, ["  breaking: GET /hello: the answer 200 is text/plain now instead of application/json"]),
            ("a new route", [("main.agni", Comment + " Says hello.", Comment + " Says goodbye.\nget \"/bye\" access public\nfn bye() -> Int {\n    return 1\n}\n\n" + Comment + " Says hello.")], 0, ["  harmless: GET /bye: a new route"]),
        ];
        foreach (var row in rows)
        {
            await kit.WriteAsync(LinesKit.Changed(shop, row.Changes), cancellationToken).ConfigureAwait(false);
            (int rowCode, string rowOutput, string rowError) = await ToolsKit.CliAsync(kit.Folder, ["web", "describe", "main.agni", "--compare", "old.json"], cancellationToken).ConfigureAwait(false);
            Check.Equal(row.Code, rowCode, row.What + "\n" + rowOutput + rowError);
            foreach (string says in row.Says)
            {
                Check.Contains(says + "\n", rowOutput);
            }

            if (row.Code == 0)
            {
                Check.DoesNotContain("breaking:", rowOutput);
            }
        }

        string files = await FilesShopAsync(cancellationToken).ConfigureAwait(false);
        await ToolsKit.CliAsync(files, ["web", "describe", "main.agni", "--out", "old.json"], cancellationToken).ConfigureAwait(false);
        (string What, string Old, string New, int Code, string Says)[] moved =
        [
            ("nothing changed", "Shows one item", "Shows one item", 0, "No changes against the older file."),
            ("a removed static address", "static \"private\" at \"/staff\" access signed_in\n", string.Empty, 1, "  breaking: STATIC /staff: the static address is removed"),
            ("a stricter static address", "at \"/app\" access public", "at \"/app\" access signed_in", 1, "  breaking: STATIC /app: stricter access: not public any more, now signed_in"),
            ("a looser static address", "at \"/staff\" access signed_in", "at \"/staff\" access public", 0, "  harmless: STATIC /staff: looser access: public now"),
            ("a new static address", "static \"private\"", "static \"site\" at \"/more\" access public\n\nstatic \"private\"", 0, "  harmless: STATIC /more: a new static address"),
            ("one kind of picture less", "kinds: [Jpeg, Png]", "kinds: [Png]", 1, "  breaking: POST /items/{}/photo: the body may not be image/jpeg any more"),
            ("one kind of picture more", "kinds: [Png]", "kinds: [Jpeg, Png]", 0, "  harmless: POST /items/{}/drawing: the body may be image/jpeg now"),
            ("a redirect that is a text now", "-> Redirect {\n    return Redirect(to: link \"/app/thanks.html\")", "-> Text {\n    return \"thanks\"", 1, "  breaking: POST /thanks: the answer 303 is removed"),
        ];
        foreach (var row in moved)
        {
            Check.Contains(row.Old, s_filesShop);
            await File.WriteAllTextAsync(Path.Combine(files, "main.agni"), s_filesShop.Replace(row.Old, row.New, StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
            (int movedCode, string movedOutput, string movedError) = await ToolsKit.CliAsync(files, ["web", "describe", "main.agni", "--compare", "old.json"], cancellationToken).ConfigureAwait(false);
            Check.Equal(row.Code, movedCode, row.What + "\n" + movedOutput + movedError);
            Check.Contains(row.Says + "\n", movedOutput);
        }

        Directory.Delete(files, recursive: true);
        await kit.WriteAsync(LinesKit.Changed(shop, ("main.agni", "value <= 100", "value <= 50")), cancellationToken).ConfigureAwait(false);
        (int jsonCode, string json, _) = await ToolsKit.CliAsync(kit.Folder, ["web", "describe", "main.agni", "--compare", "old.json", "--json"], cancellationToken).ConfigureAwait(false);
        Check.Equal(1, jsonCode, json);
        Check.Contains("{\"breaking\":true,\"route\":\"GET /find\",\"change\":\"query most has a narrower range: maximum 50\"}", json);
        static string Answer(string schema, string schemas = "{}") =>
            "{\"openapi\":\"3.1.0\",\"components\":{\"schemas\":" + schemas + "},\"paths\":{\"/hello\":{\"get\":{\"responses\":{\"200\":{\"content\":{\"application/json\":{\"schema\":" + schema + "}}}}}}}}";
        const string Reference = "{\"$ref\":\"#/components/schemas/A\"}";
        const string Text = "{\"type\":\"string\"}";
        const string Compared = "Changes against the older file:";
        (string Old, string Says)[] broken =
        [
            ("{\"swagger\": \"2.0\"}", "is not an OpenAPI 3 file with paths"),
            ("null", "is not an OpenAPI 3 file with paths"),
            ("not json", "cannot be read as JSON"),
            (new string('[', 5000), "cannot be read as JSON"),
            ("{\"openapi\":\"3.1.0\",\"paths\":{\"/hello\":{},\"/hello\":{}}}", "cannot be read as JSON"),
            ("{\"openapi\":\"3.1.0\",\"paths\":{\"/hello\":[1],\"/items\":\"x\"}}", Compared),
            ("{\"openapi\":\"3.1.0\",\"x-agni-static\":[1,{\"address\":7},{\"address\":\"/gone\",\"access\":7}],\"paths\":{}}", "breaking: STATIC /gone: the static address is removed"),
            ("{\"openapi\":\"3.1.0\",\"components\":[],\"paths\":{\"/hello\":{\"get\":{\"requestBody\":[1],\"responses\":{\"200\":\"x\"},\"x-agni-limits\":7}}}}", Compared),
            (Answer("7"), "answer cannot be compared"),
            (Answer("{\"anyOf\":[1,\"x\"]}"), "answer changed from another shape to object"),
            (Answer(Reference), "answer cannot be compared"),
            (Answer(Reference, "{\"A\":" + Reference + "}"), "answer cannot be compared"),
            (Answer(Reference, "{\"A\":{\"type\":\"object\",\"properties\":{\"self\":" + Reference + ",\"text\":" + Text + ",\"shop\":" + Text + "}}}"), "the answer field answer.self is removed"),
            (Answer("{\"type\":\"object\",\"additionalProperties\":" + Text + "}"), "answer changed from map to object"),
            (Answer("{\"type\":\"object\",\"properties\":{\"text\":{\"type\":\"string\",\"maxLength\":5},\"shop\":" + Text + "}}"), "breaking: GET /hello: answer.text has a wider range: maxLength removed"),
        ];
        await kit.WriteAsync(shop, cancellationToken).ConfigureAwait(false);
        foreach (var row in broken)
        {
            await File.WriteAllTextAsync(Path.Combine(kit.Folder, "broken.json"), row.Old, cancellationToken).ConfigureAwait(false);
            (int brokenCode, string brokenOutput, string brokenError) = await ToolsKit.CliAsync(kit.Folder, ["web", "describe", "main.agni", "--compare", "broken.json"], cancellationToken).ConfigureAwait(false);
            Check.True(brokenCode is 0 or 1, row.Old + "\n" + brokenOutput + brokenError);
            Check.Contains(row.Says, brokenOutput + brokenError);
        }

        string folder = RouteCode.Folder("tree");
        await File.WriteAllTextAsync(Path.Combine(folder, "agni.toml"), "name = \"tree\"\n\n[web]\n", cancellationToken).ConfigureAwait(false);
        string tree = "pub record Tree {\n    branches: List<Tree>\n    size: Int\n}\n\n" + RouteCode.Intent + "post \"/tree/{a}/{b}\" access public\nfn keep_tree(a: Int, b: Text, body: Tree) -> Int {\n    return 1\n}\n\nfn main() {\n}\n";
        await File.WriteAllTextAsync(Path.Combine(folder, "main.agni"), tree, cancellationToken).ConfigureAwait(false);
        await ToolsKit.CliAsync(folder, ["web", "describe", "main.agni", "--out", "old.json"], cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(folder, "main.agni"), tree.Replace("size: Int", "size: Text", StringComparison.Ordinal).Replace("a: Int, b: Text", "b: Text, a: Int", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        (int treeCode, string treeOutput, string treeError) = await ToolsKit.CliAsync(folder, ["web", "describe", "main.agni", "--compare", "old.json"], cancellationToken).ConfigureAwait(false);
        Directory.Delete(folder, recursive: true);
        Check.Equal(1, treeCode, treeOutput + treeError);
        Check.Contains("  breaking: POST /tree/{}/{}: body.size changed from integer (int64) to string\n1 breaking change.\n", treeOutput + treeError);
    }

    private static readonly string s_filesShop = FileRouteKit.Sample("shop")
        .Replace("static \"site\" at \"/app\" access public\n", "static \"site\" at \"/app\" access public\n\nstatic \"private\" at \"/staff\" access signed_in\n", StringComparison.Ordinal)
        .Replace("async fn main() {\n    await serve()\n}\n", "fn main() {\n    print(\"ready\")\n}\n\n" + FileRouteKit.Login, StringComparison.Ordinal);

    private static async Task<string> FilesShopAsync(CancellationToken cancellationToken)
    {
        string folder = RouteCode.Folder("files");
        FileRouteKit.Site(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "agni.toml"), "name = \"shop\"\n\n[web]\ncalls = \"" + FileRouteKit.Calls + "\"\n", cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(folder, "main.agni"), s_filesShop, cancellationToken).ConfigureAwait(false);
        return folder;
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static async Task<string> CertificateAsync(string folder, string name, RSA key, DateTimeOffset from, DateTimeOffset until, CancellationToken cancellationToken)
    {
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 made = request.CreateSelfSigned(from, until);
        string file = Path.Combine(folder, name + ".pem");
        await File.WriteAllTextAsync(file, made.ExportCertificatePem(), cancellationToken).ConfigureAwait(false);
        return file;
    }

    private static async Task<string> SnapshotAsync(string folder, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            lines.Add(Path.GetRelativePath(folder, file) + " " + Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)));
        }

        return string.Join('\n', lines);
    }
}
