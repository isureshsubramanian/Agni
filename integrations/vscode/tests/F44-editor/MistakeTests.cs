using System.Text.Json.Nodes;
using Agni.TestRunner;

namespace Agni.Extension.Tests;

internal static class MistakeTests
{
    [Test]
    private static async Task Mistakes_show_while_typing_and_clear_when_fixed(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync("doubles", cancellationToken).ConfigureAwait(false);
        string text = await editor.OpenAsync("b.agni", cancellationToken).ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("b.agni", [], cancellationToken).ConfigureAwait(false);
        await editor.ChangeAsync("b.agni", text.Replace("let box =", "let bx =", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("b.agni", ["12 AGNI2001"], cancellationToken).ConfigureAwait(false);
        await editor.ChangeAsync("b.agni", text, cancellationToken).ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("b.agni", [], cancellationToken).ConfigureAwait(false);

        const string Json = "record Order {\n    item_id: Int json \"itemId\"\n    note: Text?\n}\n\nfn read(body: Text) -> Result<Order, JsonError> {\n    return from_json(body, most: 5)\n}\n\nfn write(order: Order) -> Result<Text, JsonError> {\n    return to_json(order)\n}\n";
        await editor.OpenAsync("json.agni", cancellationToken, Json).ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("json.agni", [], cancellationToken).ConfigureAwait(false);
        await editor.ChangeAsync("json.agni", Json.Replace("return from_json(body, most: 5)", "let order = from_json(body)\n    return read(body)", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("json.agni", ["7 AGNI3800"], cancellationToken).ConfigureAwait(false);
        await editor.ChangeAsync("json.agni", Json, cancellationToken).ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("json.agni", [], cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task A_file_changed_outside_the_editor_is_checked_again(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync("doubles", cancellationToken).ConfigureAwait(false);
        await editor.OpenAsync("b.agni", cancellationToken).ConfigureAwait(false);
        await editor.WaitForHintsAsync("b.agni", ["8 ✓ Proved", "9 ✓ Proved"], cancellationToken).ConfigureAwait(false);
        string used = await editor.TextAsync("a.agni", cancellationToken).ConfigureAwait(false);
        await editor.WriteAsync("a.agni", used.Replace("return n * times", "return \"x\"", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        var change = new JsonObject { ["uri"] = editor.UriOf("a.agni"), ["type"] = 2 };
        await editor.NotifyAsync("workspace/didChangeWatchedFiles", new JsonObject { ["changes"] = new JsonArray(change) }, cancellationToken).ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("a.agni", ["6 AGNI2005"], cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task A_broken_promise_is_listed_with_the_input_that_breaks_it(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync(null, cancellationToken).ConfigureAwait(false);
        await editor.OpenAsync("main.agni", cancellationToken, "fn less(n: Int) -> Int\n    requires n > 0 and n < 9\n    ensures result > 0\n{\n    return n - 1\n}\n").ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("main.agni", ["3 AGNI3120"], cancellationToken).ConfigureAwait(false);
        Check.Contains("n = 1", editor.MessagesOf("main.agni"));
    }

    [Test]
    private static async Task A_one_click_fix_repairs_the_mistake(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync(null, cancellationToken).ConfigureAwait(false);
        string text = await editor.OpenAsync("main.agni", cancellationToken, "fn main() {\n    let count_ = 2\n    print(\"{count_}\")\n}\n").ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("main.agni", ["2 AGNI2016"], cancellationToken).ConfigureAwait(false);
        JsonObject parameters = editor.At("main.agni", text, "|count_");
        parameters["range"] = new JsonObject { ["start"] = parameters["position"]!.DeepClone(), ["end"] = parameters["position"]!.DeepClone() };
        JsonNode? fixes = await editor.RequestAsync("textDocument/codeAction", parameters, cancellationToken).ConfigureAwait(false);
        Check.True(fixes!.AsArray().Count > 0, "a fix is offered");
        await editor.ChangeAsync("main.agni", Edits.Apply(text, fixes[0]!["edit"]!["changes"]![editor.UriOf("main.agni")]!), cancellationToken).ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("main.agni", [], cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task A_database_program_shows_the_same_mistakes_as_agni_check(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync("shop", cancellationToken).ConfigureAwait(false);
        string text = await editor.OpenAsync("main.agni", cancellationToken).ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("main.agni", [], cancellationToken).ConfigureAwait(false);
        await editor.ChangeAsync("main.agni", text.Replace("from item where", "from items where", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("main.agni", ["17 AGNI3711"], cancellationToken).ConfigureAwait(false);
        await editor.ChangeAsync("main.agni", text, cancellationToken).ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("main.agni", [], cancellationToken).ConfigureAwait(false);
        const string Answers = "agni.database.json";
        string saved = await editor.TextAsync(Answers, cancellationToken).ConfigureAwait(false);
        const string Damaged = "agni.database.json is damaged or was changed by hand, so Agni does not use it. Look at who changed it, then run agni database check with each program of this folder.";
        foreach ((string? contents, int kind, string[] expected, string? message) in new (string?, int, string[], string?)[]
        {
            (null, 3, ["17 AGNI3711"], null),
            (saved, 1, [], null),
            ("{", 2, ["1 "], Damaged),
            (saved, 2, [], null),
            (saved.Replace("insert into order_line ( order_id", "insert into other_table ( order_id", StringComparison.Ordinal), 2, ["1 "], Damaged),
            (saved, 2, [], null),
        })
        {
            if (contents is null)
            {
                File.Delete(editor.PathOf(Answers));
            }
            else
            {
                await editor.WriteAsync(Answers, contents, cancellationToken).ConfigureAwait(false);
            }

            var change = new JsonObject { ["uri"] = editor.UriOf(Answers), ["type"] = kind };
            await editor.NotifyAsync("workspace/didChangeWatchedFiles", new JsonObject { ["changes"] = new JsonArray(change) }, cancellationToken).ConfigureAwait(false);
            await editor.WaitForDiagnosticsAsync("main.agni", expected, cancellationToken).ConfigureAwait(false);
            if (message is not null)
            {
                Check.Equal(message, editor.MessagesOf("main.agni"), Answers);
            }
        }
    }
}
