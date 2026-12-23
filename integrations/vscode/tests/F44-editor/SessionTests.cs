using System.Text.Json.Nodes;
using Agni.TestRunner;

namespace Agni.Extension.Tests;

internal static class SessionTests
{
    [Test]
    private static async Task Server_answers_bad_requests_and_keeps_running(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync("doubles", cancellationToken, initialize: false).ConfigureAwait(false);
        Check.Contains("-32002", await editor.RefusalAsync("textDocument/hover", editor.Document("a.agni"), cancellationToken).ConfigureAwait(false) ?? "accepted");
        await editor.RequestAsync("initialize", new JsonObject(), cancellationToken).ConfigureAwait(false);
        Check.Contains("-32601", await editor.RefusalAsync("textDocument/unknown", editor.Document("a.agni"), cancellationToken).ConfigureAwait(false) ?? "accepted");
        Check.Contains("-32602", await editor.RefusalAsync("textDocument/hover", new JsonObject(), cancellationToken).ConfigureAwait(false) ?? "accepted");

        string text = await editor.OpenAsync("a.agni", cancellationToken).ConfigureAwait(false);
        await editor.SendRawAsync("{not json", cancellationToken).ConfigureAwait(false);
        await editor.SendRawAsync("{\"method\":\"textDocument/didOpen\",\"params\":{\"textDocument\":{\"uri\":\"file:///x%00y.agni\",\"text\":\"fn\"}}}", cancellationToken).ConfigureAwait(false);
        await editor.SendRawAsync("{\"method\":\"textDocument/didOpen\",\"params\":{\"textDocument\":{}}}", cancellationToken).ConfigureAwait(false);
        await editor.SendRawAsync(
            "{\"method\":\"textDocument/didChange\",\"params\":{\"textDocument\":{\"uri\":\"" + editor.UriOf("a.agni") + "\"},\"contentChanges\":[{\"text\":\"\\ud83d\"}]}}",
            cancellationToken).ConfigureAwait(false);
        await editor.ChangeAsync("a.agni", text, cancellationToken).ConfigureAwait(false);
        await editor.WaitForDiagnosticsAsync("a.agni", [], cancellationToken).ConfigureAwait(false);
        Check.True(editor.IsRunning, "the server is still running");
    }

    [Test]
    private static async Task Server_stops_cleanly_during_a_verify(CancellationToken cancellationToken)
    {
        await using EditorSession editor = await EditorSession.StartAsync("doubles", cancellationToken).ConfigureAwait(false);
        await editor.OpenAsync("b.agni", cancellationToken).ConfigureAwait(false);
        Task<string?> verify = editor.RefusalAsync("agni/verify", editor.Document("b.agni"), cancellationToken);
        Check.Equal(0, await editor.StopAsync(cancellationToken).ConfigureAwait(false), "exit code");
        await ((Task)verify).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
