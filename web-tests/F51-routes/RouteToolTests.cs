using Agni.Cli;
using Agni.TestRunner;

namespace Agni.Web.Tests.Routes;

internal static class RouteToolTests
{
    private const string Project = "name = \"shop\"\n\n[web]\n";

    [Test]
    private static async Task Check_fmt_verify_and_explain_understand_route_lines(CancellationToken cancellationToken)
    {
        string shop = RouteCode.Sample("shop");
        string folder = RouteCode.Folder("tools");
        try
        {
            string file = Path.Combine(folder, "main.agni");
            await File.WriteAllTextAsync(Path.Combine(folder, "agni.toml"), Project, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(file, shop.Replace("get \"/items/{id}\" access public", "get   \"/items/{id}\"   access  public", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
            await ApprovalKit.ApproveAsync(folder, "main.agni", cancellationToken).ConfigureAwait(false);
            (string[] Arguments, int Exit, string Shows)[] rows =
            [
                (["check", "main.agni"], 0, string.Empty),
                (["fmt", "main.agni", "--check"], 1, string.Empty),
                (["fmt", "main.agni"], 0, string.Empty),
                (["fmt", "main.agni", "--check"], 0, string.Empty),
                (["verify", "main.agni"], 0, "remove_item"),
                (["explain", "main.agni:49"], 0, "id != 13"),
                (["check", "main.agni", "--json"], 0, "\"diagnostics\""),
            ];
            foreach (var row in rows)
            {
                ProcessResult result = await RouteCode.CliAsync(folder, row.Arguments, cancellationToken).ConfigureAwait(false);
                string what = string.Join(' ', row.Arguments) + "\n" + result.Output + result.Error;
                Check.Equal(row.Exit, result.ExitCode, what);
                Check.Contains(row.Shows, result.Output + result.Error);
            }

            Check.Equal(shop, await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false), "laid out like the sample");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task Structured_edits_keep_route_lines_with_their_functions(CancellationToken cancellationToken)
    {
        string shop = RouteCode.Sample("shop");
        string folder = RouteCode.Folder("edits");
        try
        {
            string file = Path.Combine(folder, "main.agni");
            await File.WriteAllTextAsync(Path.Combine(folder, "agni.toml"), Project, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(file, shop, cancellationToken).ConfigureAwait(false);
            (string[] Arguments, string Kept)[] rows =
            [
                (["edit", "main.agni", "add-line", "--fn", "get_item", "--text", "requires id != 999"],
                    " Gives one item.\nget \"/items/{id}\" access public\nfn get_item(id: ItemId) -> Text\n    requires id != 999\n{"),
                (["edit", "main.agni", "replace-body", "--fn", "start", "--text", "{\n    return \"hello\"\n}"],
                    " Shows the start page.\nget \"/\" access public\nfn start() -> Text {\n    return \"hello\"\n}"),
                (["edit", "main.agni", "replace-line", "--fn", "remove_item", "--line", "1", "--text", "requires id != 14"],
                    "delete \"/items/{id}\" access Manager needs fresh, device\nfn remove_item(id: ItemId) -> Int\n    requires id != 14\n{"),
                (["edit", "main.agni", "insert-function", "--after", "start", "--text", RouteCode.Intent + "get \"/hello\" access signed_in\nfn hello() -> Text {\n    return \"hi\"\n}"],
                    "    return \"hello\"\n}\n\n" + RouteCode.Intent + "get \"/hello\" access signed_in\nfn hello() -> Text {\n    return \"hi\"\n}\n"),
                (["edit", "main.agni", "remove-line", "--fn", "remove_item", "--line", "1"],
                    "delete \"/items/{id}\" access Manager needs fresh, device\nfn remove_item(id: ItemId) -> Int {"),
            ];
            foreach (var row in rows)
            {
                ProcessResult result = await RouteCode.CliAsync(folder, row.Arguments, cancellationToken).ConfigureAwait(false);
                string what = string.Join(' ', row.Arguments) + "\n" + result.Output + result.Error;
                Check.Equal(0, result.ExitCode, what);
                string text = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
                Check.Contains(row.Kept, text);
                ProcessResult check = await RouteCode.CliAsync(folder, ["check", "main.agni"], cancellationToken).ConfigureAwait(false);
                string found = check.Output + check.Error;
                Check.Equal(1, check.ExitCode, "check after " + what + found);
                Check.Equal(3, ApprovalKit.Unapproved(found), "only the three public routes wait for a person after " + what + found);
                Check.Equal(3, found.Split(": error ").Length - 1, "no other error after " + what + found);
            }

            ProcessResult moved = await RouteCode.CliAsync(folder, ["edit", "main.agni", "insert-function", "--after", "start", "--text", "get \"/x\" access public\nfn x() {\n}"], cancellationToken).ConfigureAwait(false);
            Check.True(moved.ExitCode != 0, "a route function without an intent line is refused: " + moved.Output + moved.Error);
            Check.DoesNotContain("fn x()", await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
