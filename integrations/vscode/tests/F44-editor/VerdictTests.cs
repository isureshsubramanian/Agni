using System.Text.Json.Nodes;
using Agni.TestRunner;

namespace Agni.Extension.Tests;

internal static class VerdictTests
{
    private const string Mixed = """
        fn kept(n: Int) -> Int
            requires n >= 0 and n <= 9
            ensures result == n + 1
        {
            return n + 1
        }

        fn broken(n: Int) -> Int
            ensures result > 3
        {
            return 3
        }

        fn main() {
            print("{kept(2)}")
        }

        """;

    private static readonly string[] Both = ["8 ✓ Proved", "9 ✓ Proved"];

    [Test]
    private static async Task Each_promise_shows_its_verdict_and_what_it_means(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync(null, cancellationToken).ConfigureAwait(false);
        await editor.OpenAsync("main.agni", cancellationToken, Mixed.ReplaceLineEndings("\n")).ConfigureAwait(false);
        await editor.WaitForHintsAsync("main.agni", ["2 ✓ Proved", "3 ✓ Proved", "9 ✗ Broken"], cancellationToken).ConfigureAwait(false);
        string[] hints = await editor.HintsAsync("main.agni", cancellationToken, tooltips: true).ConfigureAwait(false);
        Check.Equal("2 ✓ Proved | Proved: every call in this program follows this rule.", hints[0]);
        Check.Equal("3 ✓ Proved | Proved: true for every possible input.", hints[1]);
    }

    [Test]
    private static async Task Verdicts_hide_while_text_is_unsaved_and_return_after_undo(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync("doubles", cancellationToken).ConfigureAwait(false);
        string text = await editor.OpenAsync("b.agni", cancellationToken).ConfigureAwait(false);
        await editor.WaitForHintsAsync("b.agni", Both, cancellationToken).ConfigureAwait(false);
        await editor.ChangeAsync("b.agni", text + "\n", cancellationToken).ConfigureAwait(false);
        await editor.WaitForHintsAsync("b.agni", [], cancellationToken).ConfigureAwait(false);
        await editor.ChangeAsync("b.agni", text, cancellationToken).ConfigureAwait(false);
        await editor.WaitForHintsAsync("b.agni", Both, cancellationToken).ConfigureAwait(false);

        string used = await editor.OpenAsync("a.agni", cancellationToken).ConfigureAwait(false);
        await editor.ChangeAsync("a.agni", used + "\n", cancellationToken).ConfigureAwait(false);
        await editor.WaitForHintsAsync("b.agni", [], cancellationToken).ConfigureAwait(false);
        await editor.CloseAsync("a.agni", cancellationToken).ConfigureAwait(false);
        await editor.WaitForHintsAsync("b.agni", Both, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Verify_after_a_save_reports_the_whole_file(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync("doubles", cancellationToken).ConfigureAwait(false);
        string text = await editor.OpenAsync("b.agni", cancellationToken).ConfigureAwait(false);
        foreach (int pause in new[] { 0, 300, 600, 900 })
        {
            text += "\n";
            await editor.SaveAsync("b.agni", text, cancellationToken).ConfigureAwait(false);
            await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
            JsonNode? answer = await editor.RequestAsync("agni/verify", editor.Document("b.agni"), cancellationToken).ConfigureAwait(false);
            Check.Contains("promises proved", (string)answer!["summary"]!);
            Check.Equal(0, (int)answer["broken"]!, "broken promises");
        }
    }

    [Test]
    private static async Task Verify_drops_its_result_when_a_used_file_changes(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync("doubles", cancellationToken).ConfigureAwait(false);
        await editor.OpenAsync("b.agni", cancellationToken).ConfigureAwait(false);
        string used = await editor.OpenAsync("a.agni", cancellationToken).ConfigureAwait(false);
        await editor.WaitForHintsAsync("b.agni", Both, cancellationToken).ConfigureAwait(false);
        Task<JsonNode?> verify = editor.RequestAsync("agni/verify", editor.Document("b.agni"), cancellationToken);
        await editor.HintsAsync("b.agni", cancellationToken).ConfigureAwait(false);
        await editor.ChangeAsync("a.agni", used + "\n", cancellationToken).ConfigureAwait(false);
        Check.Contains("A file changed", (string)(await verify.ConfigureAwait(false))!["summary"]!);
        Check.SameItems([], await editor.HintsAsync("b.agni", cancellationToken).ConfigureAwait(false), "verdicts");
    }
}
