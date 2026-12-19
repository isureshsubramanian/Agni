using System.Text.Json;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Loops;

internal static class LoopVerifyCliTests
{
    private const string Counting =
        "fn count(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == n\n{\n    var i = 0\n    while i < n\n        invariant 0 <= i and i <= n\n        invariant i <= 5\n        decreases n - i\n    {\n        i += 1\n    }\n    return i\n}\n\n"
        + "fn main() {\n    print(\"{count(3)}\")\n}\n";

    [Test(Smoke = true)]
    private static async Task Verify_lists_each_loop_promise_with_its_verdict(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f21-verify");
        await kit.WriteAsync("count.agni", Counting, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "count.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "a loop promise that is not proved does not fail the command. " + result.Error);
        Check.Contains("Proved    count  invariant 0 <= i and i <= n", result.Output);
        Check.Contains("not sure  count  invariant i <= 5\n          is not kept: it may be false after one more time round the loop", result.Output);
        Check.Contains("Proved    count  decreases n - i", result.Output);
        Check.Contains("Proved    count  ensures result == n\n", result.Output);
        Check.Contains("count.agni: 2 of 2 promises proved;", result.Output);
    }

    [Test]
    private static async Task Verify_writes_loop_promises_to_json(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f21-verify-json");
        await kit.WriteAsync("count.agni", Counting, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "count.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        using JsonDocument document = JsonDocument.Parse(result.Output);
        JsonElement loops = document.RootElement.GetProperty("loops");
        Check.Equal(3, loops.GetArrayLength(), "loop promises");
        JsonElement broken = loops[1];
        Check.Equal("invariant", broken.GetProperty("kind").GetString(), "kind");
        Check.Equal("invariant i <= 5", broken.GetProperty("text").GetString(), "text");
        Check.Equal("not-kept", broken.GetProperty("fails").GetString(), "which part failed");
        Check.Equal("decreases", loops[2].GetProperty("kind").GetString(), "kind of the last");
        Check.True(!loops[2].TryGetProperty("fails", out _), "a proved line names no failure");
    }
}
