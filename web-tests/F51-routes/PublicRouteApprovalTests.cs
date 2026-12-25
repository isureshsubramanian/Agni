using System.Text.Json.Nodes;
using Agni.Lock;
using Agni.TestRunner;

namespace Agni.Web.Tests.Routes;

internal static class PublicRouteApprovalTests
{
    private const string Entry = """{"kind": "public route", "program": "shop", "route": "GET /items/{}", "function": "main.get_item", "approvedBy": "Pat"}""";

    private static readonly string Slashes = new('/', 2);

    [Test]
    private static async Task The_approval_file_part_reads_writes_in_order_and_refuses_damage(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Part, string? Problem)[] rows =
        [
            (string.Empty, null),
            ("[" + Entry + "]", null),
            ("{}", "its \"openToEverybody\" is not a list"),
            ("[1]", "an entry in \"openToEverybody\" is not an object"),
            ("[" + Entry.Replace("\"public route\"", "\"shared table\"", StringComparison.Ordinal) + "]", "has the unknown kind 'shared table'"),
            ("[" + Entry.Replace("\"kind\": \"public route\", ", string.Empty, StringComparison.Ordinal) + "]", "has no \"kind\""),
            ("[" + Entry.Replace("\"Pat\"}", "\"Pat\", \"note\": \"x\"}", StringComparison.Ordinal) + "]", "has the unknown field 'note'"),
            ("[" + Entry.Replace("\"Pat\"}", "\"Pat\", \"function\": \"main.stock\"}", StringComparison.Ordinal) + "]", "has the field 'function' twice"),
            ("[" + Entry + ", " + Entry.Replace("main.get_item", "main.other", StringComparison.Ordinal) + "]", "the public route GET /items/{} is listed twice"),
            ("[" + Entry.Replace("GET /items/{}", "GET /items/{id}", StringComparison.Ordinal) + "]", "is not a method and an address shape"),
            ("[" + Entry.Replace("GET /items/{}", "HEAD /", StringComparison.Ordinal) + "]", "is not a method and an address shape"),
            ("[" + Entry.Replace("GET /items/{}", "GET items", StringComparison.Ordinal) + "]", "is not a method and an address shape"),
            ("[" + Entry.Replace("GET /items/{}", "GET /items/", StringComparison.Ordinal) + "]", "is not a method and an address shape"),
            ("[" + Entry.Replace("main.get_item", "get_item", StringComparison.Ordinal) + "]", "which is not a full function name"),
            ("[" + Entry.Replace("main.get_item", "my shop.get_item", StringComparison.Ordinal) + "]", null),
            ("[" + Entry.Replace("main.get_item", "main\u202Ex.get_item", StringComparison.Ordinal) + "]", "which is not a full function name"),
            ("[" + Entry.Replace("\"shop\"", "\"sh\u202Eop\"", StringComparison.Ordinal) + "]", "has no usable \"approvedBy\" or \"program\""),
            ("[" + Entry.Replace("\"Pat\"", "\" \"", StringComparison.Ordinal) + "]", "has no usable \"approvedBy\""),
            ("[" + Entry.Replace("\"Pat\"", "5", StringComparison.Ordinal) + "]", "needs \"program\", \"route\", \"function\" and \"approvedBy\" as texts"),
            ("[" + Entry.Replace("\"program\": \"shop\", ", string.Empty, StringComparison.Ordinal) + "]", "needs \"program\""),
        ];
        var wrong = new List<string>();
        foreach ((string part, string? problem) in rows)
        {
            string text = "{\"sheetVersion\": 1, \"functions\": [], \"foreign\": [], \"assumptionCount\": 0"
                + (part.Length == 0 ? string.Empty : ", \"" + OpenApprovals.Field + "\": " + part) + "}";
            (Baseline? read, IReadOnlyList<string> problems) = Baseline.Read(text);
            string said = string.Join("; ", problems);
            bool right = problem is null
                ? read is not null && read.OpenToEverybody.Count == (part.Length == 0 ? 0 : 1)
                : read is null && said.Contains(problem, StringComparison.Ordinal);
            if (!right)
            {
                wrong.Add(part + " => " + (read is null ? said : "read " + read.OpenToEverybody.Count + " entries"));
            }
        }

        Check.Equal(string.Empty, string.Join("\n", wrong));
        OpenApproval read0 = Baseline.Read("{\"sheetVersion\": 1, \"functions\": [], \"foreign\": [], \"assumptionCount\": 0, \"openToEverybody\": [" + Entry + "]}")
            .Baseline!.OpenToEverybody.Single();
        Check.Equal(new OpenApproval(OpenKind.PublicRoute, "shop", "GET /items/{}", "main.get_item", "Pat"), read0);
        var post = new OpenApproval(OpenKind.PublicRoute, "shop", "POST /contact", "main.contact", "Ann");
        var start = new OpenApproval(OpenKind.PublicRoute, "shop", "GET /", "main.start", "Ann");
        JsonNode first = JsonNode.Parse("{\"sheetVersion\": 1}")!;
        JsonNode second = JsonNode.Parse("{\"sheetVersion\": 1, \"openToEverybody\": []}")!;
        OpenApprovals.Put(first, [post, read0, start]);
        OpenApprovals.Put(second, [start, post, read0]);
        string written = first.ToJsonString();
        Check.Equal(written, second.ToJsonString(), "the same approvals are written the same way, whatever their order");
        Check.True(written.IndexOf("GET /\"", StringComparison.Ordinal) < written.IndexOf("GET /items/{}", StringComparison.Ordinal)
            && written.IndexOf("GET /items/{}", StringComparison.Ordinal) < written.IndexOf("POST /contact", StringComparison.Ordinal), written);
        JsonNode none = JsonNode.Parse("{\"sheetVersion\": 1, \"openToEverybody\": []}")!;
        OpenApprovals.Put(none, []);
        Check.Equal("{\"sheetVersion\":1}", none.ToJsonString(), "no public route leaves no part behind");
    }

    [Test(TimeoutSeconds = 600)]
    private static async Task Every_command_but_test_refuses_an_unapproved_public_route(CancellationToken cancellationToken)
    {
        string folder = await ApprovalKit.FolderAsync("commands", ApprovalKit.ShopProject, ["main.agni"], "shop", cancellationToken).ConfigureAwait(false);
        string plain = await ApprovalKit.FolderAsync("plain", "name = \"plain\"\n", ["main.agni"], "plain", cancellationToken).ConfigureAwait(false);
        try
        {
            (string[] Arguments, int Exit, string Shows, int Unapproved)[] rows =
            [
                (["check", "main.agni"], 1, "Promises: ", 2),
                (["check", "main.agni", "--json"], 1, "\"code\":\"AGNI3895\"", 0),
                (["build", "main.agni"], 1, "get \"/items/{id}\" access public, answered by main.get_item", 2),
                (["build", "main.agni", "--msbuild"], 1, "main.agni(11,1): error AGNI3895: ", 2),
                (["run", "main.agni"], 1, "'agni contracts main.agni --approve' at a terminal", 2),
                (["verify", "main.agni"], 1, "post \"/contact\" access public, answered by main.contact", 2),
                (["test", "main.agni"], 0, string.Empty, 0),
                (["contracts", "main.agni"], 0, "get_item", 0),
                (["contracts", "main.agni", "--approve"], 1, "error AGNI3896: Approving a public route needs a person at a terminal", 0),
            ];
            var wrong = new List<string>();
            foreach (var row in rows)
            {
                ProcessResult result = await RouteCode.CliAsync(folder, row.Arguments, cancellationToken).ConfigureAwait(false);
                string shown = result.Output + result.Error;
                if (result.ExitCode != row.Exit || !shown.Contains(row.Shows, StringComparison.Ordinal) || ApprovalKit.Unapproved(shown) != row.Unapproved)
                {
                    wrong.Add($"{string.Join(' ', row.Arguments)}: exit {result.ExitCode}\n{shown}");
                }
            }

            Check.Equal(string.Empty, string.Join("\n", wrong));
            Check.True(!File.Exists(Path.Combine(folder, "bin", "main.dll")), "a refused build writes no program");
            Check.True(!File.Exists(ApprovalKit.Baseline(folder)), "a refused approval writes no approval file");

            await File.WriteAllTextAsync(ApprovalKit.Baseline(folder),
                "{\"sheetVersion\": 1, \"functions\": [], \"foreign\": [], \"assumptionCount\": 0, \"openToEverybody\": \"all\"}\n", cancellationToken).ConfigureAwait(false);
            ProcessResult damaged = await RouteCode.CliAsync(folder, ["build", "main.agni"], cancellationToken).ConfigureAwait(false);
            Check.Equal(1, damaged.ExitCode, damaged.Output + damaged.Error);
            Check.Contains("AGNI3046: The baseline main.baseline.json cannot be used: its \"openToEverybody\" is not a list.", damaged.Output + damaged.Error);

            ProcessResult approved = await RouteCode.CliAsync(plain, ["contracts", "main.agni", "--approve"], cancellationToken).ConfigureAwait(false);
            Check.Equal(0, approved.ExitCode, "a program without [web] is approved without a terminal, as before\n" + approved.Output + approved.Error);
            Check.DoesNotContain("public route", approved.Output + approved.Error);
            Check.DoesNotContain(OpenApprovals.Field, await File.ReadAllTextAsync(ApprovalKit.Baseline(plain), cancellationToken).ConfigureAwait(false));
            ProcessResult built = await RouteCode.CliAsync(plain, ["build", "main.agni"], cancellationToken).ConfigureAwait(false);
            Check.Equal(0, built.ExitCode, built.Output + built.Error);
        }
        finally
        {
            ApprovalKit.Remove(folder);
            ApprovalKit.Remove(plain);
        }
    }

    [Test(TimeoutSeconds = 600)]
    private static async Task A_person_approves_a_public_route_once_and_only_route_changes_ask_again(CancellationToken cancellationToken)
    {
        string folder = await ApprovalKit.FolderAsync("once", ApprovalKit.ShopProject, ["main.agni"], "shop", cancellationToken).ConfigureAwait(false);
        string file = Path.Combine(folder, "main.agni");
        string original = ApprovalKit.Part("shop main.agni");
        try
        {
            (int exit, string output, string shown) = await ApprovalKit.InProcessAsync(folder, "yes\n" + ApprovalKit.Person + "\n", cancellationToken, "contracts", "main.agni", "--approve")
                .ConfigureAwait(false);
            Check.Equal(0, exit, output + shown);
            Check.Contains("This is the first approval of main.agni. From then on a changed promise in this file needs a person's approval too.\n"
                + "This step also approves these other changes:\n  added promise of get_item: requires id != 13\n"
                + "These routes let everybody call them, also people who are not signed in:\n"
                + "  get \"/items/{id}\" access public: everybody can call main.get_item, also people who are not signed in\n"
                + "  post \"/contact\" access public: everybody can call main.contact, also people who are not signed in\n"
                + "Type yes to let everybody call these routes and to approve everything else shown above.\nEnter the approver's name.\n", shown);
            Check.Contains("added public route GET /items/{} that everybody can call, answered by main.get_item, approved by Pat Reviewer", output);
            Check.DoesNotContain("/stock", shown + output);
            string approval = await File.ReadAllTextAsync(ApprovalKit.Baseline(folder), cancellationToken).ConfigureAwait(false);
            Check.Contains("\"route\": \"POST /contact\",\n      \"function\": \"main.contact\",\n      \"approvedBy\": \"Pat Reviewer\"", approval);

            (exit, output, shown) = await ApprovalKit.InProcessAsync(folder, null, cancellationToken, "contracts", "main.agni", "--approve").ConfigureAwait(false);
            Check.Equal(0, exit, "nothing new needs no person at the terminal\n" + output + shown);
            Check.DoesNotContain("Type yes", shown);
            Check.Equal(approval, await File.ReadAllTextAsync(ApprovalKit.Baseline(folder), cancellationToken).ConfigureAwait(false), "approving again changes nothing");

            string hello = "\n" + Slashes + " Says hello.\nget \"/hello\" access public\nfn hello() -> Text {\n    return \"hello\"\n}\n";
            string main = "fn main() {\n    print(get_item(5))\n}\n";
            (string Change, string Text, int Unapproved)[] rows =
            [
                ("the body", original.Replace("return \"item {id}\"", "return \"the item {id}\"", StringComparison.Ordinal), 0),
                ("the intent", original.Replace("Gives one item.", "Gives one item of the shop.", StringComparison.Ordinal), 0),
                ("the order", main + "\n" + original.Replace("\n" + main, string.Empty, StringComparison.Ordinal), 0),
                ("the names of the pieces", original.Replace("{id}", "{item}", StringComparison.Ordinal).Replace("id: Int", "item: Int", StringComparison.Ordinal)
                    .Replace("id != 13", "item != 13", StringComparison.Ordinal), 0),
                ("a query added", original.Replace("\"/items/{id}\"", "\"/items/{id}?sort={sort}\"", StringComparison.Ordinal)
                    .Replace("id: Int)", "id: Int, sort: Text?)", StringComparison.Ordinal).Replace("print(get_item(5))", "print(\"hi\")", StringComparison.Ordinal), 0),
                ("a public route made signed_in", original.Replace("post \"/contact\" access public", "post \"/contact\" access signed_in", StringComparison.Ordinal), 0),
                ("the address", original.Replace("\"/items/{id}\"", "\"/item/{id}\"", StringComparison.Ordinal), 1),
                ("the method", original.Replace("post \"/contact\"", "put \"/contact\"", StringComparison.Ordinal), 1),
                ("a role route made public", original.Replace("get \"/stock\" access Manager", "get \"/stock\" access public", StringComparison.Ordinal), 1),
                ("another function at the address", original.Replace("get_item", "find_item", StringComparison.Ordinal), 1),
                ("a new public route", original + hello, 1),
            ];
            var wrong = new List<string>();
            foreach (var row in rows)
            {
                await File.WriteAllTextAsync(file, row.Text, cancellationToken).ConfigureAwait(false);
                (int checkExit, string checkOutput, string checkShown) = await ApprovalKit.InProcessAsync(folder, null, cancellationToken, "check", "main.agni")
                    .ConfigureAwait(false);
                if (ApprovalKit.Unapproved(checkOutput + checkShown) != row.Unapproved || (row.Unapproved > 0 && checkExit != 1))
                {
                    wrong.Add($"{row.Change}: exit {checkExit}\n{checkOutput}{checkShown}");
                }
            }

            Check.Equal(string.Empty, string.Join("\n", wrong));

            await File.WriteAllTextAsync(file, original + hello, cancellationToken).ConfigureAwait(false);
            foreach ((string answers, string refusal) in new[] { ("no\n", "The public routes were not approved"), ("yes\n\n", "A named approver is required") })
            {
                (exit, output, shown) = await ApprovalKit.InProcessAsync(folder, answers, cancellationToken, "contracts", "main.agni", "--approve").ConfigureAwait(false);
                Check.Equal(1, exit, output + shown);
                Check.Contains("error AGNI3896: " + refusal, shown);
                Check.Equal(approval, await File.ReadAllTextAsync(ApprovalKit.Baseline(folder), cancellationToken).ConfigureAwait(false), "a refused approval writes nothing");
            }

            await File.WriteAllTextAsync(file, original.Replace("\"/items/{id}\"", "\"/item/{id}\"", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
            (exit, output, shown) = await ApprovalKit.InProcessAsync(folder, "yes\n", cancellationToken, "contracts", "main.agni", "--approve", "--by", "Ann")
                .ConfigureAwait(false);
            Check.Equal(0, exit, output + shown);
            Check.Contains("These approvals are removed, because no public route of this file matches them any more:\n  GET /items/{}, answered by main.get_item\n", shown);
            Check.Contains("added public route GET /item/{} that everybody can call, answered by main.get_item, approved by Ann", output);
            Check.Contains("removed public route GET /items/{} of the program shop answered by main.get_item", output);
            approval = await File.ReadAllTextAsync(ApprovalKit.Baseline(folder), cancellationToken).ConfigureAwait(false);
            Check.DoesNotContain("GET /items/{}", approval);
            Check.Contains("\"approvedBy\": \"Pat Reviewer\"", approval);

            await File.WriteAllTextAsync(file, original.Replace("\"/items/{id}\" access public", "\"/item/{id}\" access signed_in", StringComparison.Ordinal), cancellationToken)
                .ConfigureAwait(false);
            (exit, output, shown) = await ApprovalKit.InProcessAsync(folder, null, cancellationToken, "contracts", "main.agni", "--approve").ConfigureAwait(false);
            Check.Equal(0, exit, "removing a public route needs no person at the terminal\n" + output + shown);
            Check.Contains("removed public route GET /item/{} of the program shop answered by main.get_item", output);
            Check.DoesNotContain("GET /item/{}", await File.ReadAllTextAsync(ApprovalKit.Baseline(folder), cancellationToken).ConfigureAwait(false));

            foreach ((string name, int approveExit, string shows, int checkExit) in new[]
            {
                ("my shop.agni", 0, "everybody can call my shop.get_item", 0),
                ("shop\u202Ex.agni", 1, "shop\\u{202E}x.get_item", 1),
            })
            {
                await File.WriteAllTextAsync(Path.Combine(folder, name), original, cancellationToken).ConfigureAwait(false);
                (exit, output, shown) = await ApprovalKit.InProcessAsync(folder, "yes\nPat\n", cancellationToken, "contracts", name, "--approve").ConfigureAwait(false);
                Check.Equal(approveExit, exit, output + shown);
                Check.Contains(shows, shown);
                Check.Equal(approveExit == 0, File.Exists(ApprovalKit.Baseline(folder, name)), "only a name that can be shown is approved: " + name);
                (exit, output, shown) = await ApprovalKit.InProcessAsync(folder, null, cancellationToken, "check", name).ConfigureAwait(false);
                Check.Equal(checkExit, exit, "the approval is read back for " + name + "\n" + output + shown);
            }

            await File.WriteAllTextAsync(Path.Combine(folder, "my shop.agni"),
                original.Replace("    requires id != 13\n", string.Empty, StringComparison.Ordinal) + hello, cancellationToken).ConfigureAwait(false);
            (exit, output, shown) = await ApprovalKit.InProcessAsync(folder, "no\n", cancellationToken, "contracts", "my shop.agni", "--approve").ConfigureAwait(false);
            Check.Equal(1, exit, output + shown);
            Check.Contains("  removed promise of get_item: requires id != 13\n", shown);
            Check.DoesNotContain("first approval", shown);
        }
        finally
        {
            ApprovalKit.Remove(folder);
        }
    }

    [Test(TimeoutSeconds = 900)]
    private static async Task Attempts_to_get_around_the_approval_are_refused(CancellationToken cancellationToken)
    {
        string shop = await ApprovalKit.FolderAsync("around", ApprovalKit.ShopProject, ["main.agni"], "shop", cancellationToken).ConfigureAwait(false);
        string other = await ApprovalKit.FolderAsync("other", "name = \"other\"\n\n[web]\n", ["main.agni"], "shop", cancellationToken).ConfigureAwait(false);
        string modules = await ApprovalKit.FolderAsync("modules", ApprovalKit.ShopProject, ["main.agni", "items.agni"], "two-modules", cancellationToken).ConfigureAwait(false);
        try
        {
            await ApprovalKit.ApproveAsync(shop, "main.agni", cancellationToken).ConfigureAwait(false);
            string approval = await File.ReadAllTextAsync(ApprovalKit.Baseline(shop), cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(ApprovalKit.Baseline(other), approval, cancellationToken).ConfigureAwait(false);
            (string Attempt, string Folder, string[] Arguments, Func<Task> Before, int Exit, string Shows)[] rows =
            [
                ("the approved program builds", shop, ["build", "main.agni"], () => Task.CompletedTask, 0, "Built main.agni"),
                ("an approval copied from another program", other, ["build", "main.agni"], () => Task.CompletedTask, 1, "answered by main.get_item"),
                ("an approval for another function", shop, ["build", "main.agni"],
                    () => File.WriteAllTextAsync(ApprovalKit.Baseline(shop), approval.Replace("\"main.get_item\"", "\"main.stock\"", StringComparison.Ordinal), cancellationToken),
                    1, "answered by main.get_item"),
                ("an approval of the other module", modules, ["build", "main.agni"],
                    () => ApprovalKit.ApproveAsync(modules, "main.agni", cancellationToken), 1, "get \"/items\" access public, answered by items.show. Ask a person to read it and to run 'agni contracts items.agni --approve'"),
                ("the other module's approval file copied", modules, ["build", "main.agni"],
                    async () => await File.WriteAllTextAsync(ApprovalKit.Baseline(modules, "items.agni"),
                        await File.ReadAllTextAsync(ApprovalKit.Baseline(modules), cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false),
                    1, "answered by items.show"),
                ("a cached build from before the change", shop, ["build", "main.agni"], async () =>
                {
                    await File.WriteAllTextAsync(ApprovalKit.Baseline(shop), approval, cancellationToken).ConfigureAwait(false);
                    await File.AppendAllTextAsync(Path.Combine(shop, "main.agni"), "\n" + Slashes + " Says hello.\nget \"/hello\" access public\nfn hello() -> Text {\n    return \"hello\"\n}\n",
                        cancellationToken).ConfigureAwait(false);
                }, 1, "get \"/hello\" access public"),
                ("a cached run", shop, ["run", "main.agni"], () => Task.CompletedTask, 1, "get \"/hello\" access public"),
                ("a build by .NET project files", shop, ["build", "main.agni", "--msbuild", "--assembly-name", "shop"], () => Task.CompletedTask, 1, "error AGNI3895"),
            ];
            var wrong = new List<string>();
            byte[]? before = null;
            foreach (var row in rows)
            {
                await row.Before().ConfigureAwait(false);
                ProcessResult result = await RouteCode.CliAsync(row.Folder, row.Arguments, cancellationToken).ConfigureAwait(false);
                string shown = result.Output + result.Error;
                if (result.ExitCode != row.Exit || !shown.Contains(row.Shows, StringComparison.Ordinal) || (row.Exit == 1 && ApprovalKit.Unapproved(shown) == 0))
                {
                    wrong.Add($"{row.Attempt}: exit {result.ExitCode}\n{shown}");
                }

                before ??= await File.ReadAllBytesAsync(Path.Combine(shop, "bin", "main.dll"), cancellationToken).ConfigureAwait(false);
            }

            Check.Equal(string.Empty, string.Join("\n", wrong));
            byte[] after = await File.ReadAllBytesAsync(Path.Combine(shop, "bin", "main.dll"), cancellationToken).ConfigureAwait(false);
            Check.True(before!.SequenceEqual(after), "a refused build leaves the program of the approved build alone");

            File.Delete(ApprovalKit.Baseline(modules, "items.agni"));
            await ApprovalKit.ApproveAsync(modules, "items.agni", cancellationToken).ConfigureAwait(false);
            ProcessResult both = await RouteCode.CliAsync(modules, ["build", "main.agni"], cancellationToken).ConfigureAwait(false);
            Check.Equal(0, both.ExitCode, "each module approved in its own approval file\n" + both.Output + both.Error);

            var pretending = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["TERM"] = "xterm-256color", ["AGNI_PERSON"] = "yes", ["AGNI_APPROVER"] = "Pat", ["CI"] = "false", ["SSH_TTY"] = "/dev/pts/0", ["PS1"] = "$ ",
            };
            foreach (string[] arguments in new[] { new[] { "contracts", "main.agni", "--approve" }, ["contracts", "main.agni", "--approve", "--by", "Pat", "--json"] })
            {
                (int exit, string output) = await ApprovalKit.PipedAsync(shop, arguments, "yes\nPat\nyes\n", pretending, cancellationToken).ConfigureAwait(false);
                Check.Equal(1, exit, output);
                Check.Contains("AGNI3896", output);
                Check.Equal(approval, await File.ReadAllTextAsync(ApprovalKit.Baseline(shop), cancellationToken).ConfigureAwait(false), "piped answers approve nothing");
            }
        }
        finally
        {
            ApprovalKit.Remove(shop);
            ApprovalKit.Remove(other);
            ApprovalKit.Remove(modules);
        }
    }
}
