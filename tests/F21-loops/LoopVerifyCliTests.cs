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
    private static async Task Verify_lists_loop_promises_in_text_and_JSON(CancellationToken cancellationToken)
    {
        (string Label, string Folder, string[] Options, Action<ProcessResult> CheckResult)[] rows =
        [
            ("text", "f21-verify", [], static result =>
            {
                Check.Equal(1, result.ExitCode, "the run of the prover's case n = 6 stops at invariant i <= 5, so it is Broken and fails the command (D-376). " + result.Error);
                Check.Contains("Proved    count  invariant 0 <= i and i <= n", result.Output);
                Check.Contains("Broken    count  invariant i <= 5\n          is not kept when run with n = 6\n", result.Output);
                Check.Contains("Proved    count  decreases n - i", result.Output);
                Check.Contains("Proved    count  ensures result == n\n", result.Output);
                Check.Contains("count.agni: 2 of 2 promises proved; 1 of 1 arithmetic check proved; 2 of 3 loop promises proved, 1 broken.", result.Output);
            }),
            ("JSON", "f21-verify-json", ["--json"], static result =>
            {
                Check.Equal(1, result.ExitCode, "exit code: invariant i <= 5 is Broken");
                using JsonDocument document = JsonDocument.Parse(result.Output);
                JsonElement loops = document.RootElement.GetProperty("loops");
                Check.Equal(3, loops.GetArrayLength(), "loop promises");
                JsonElement broken = loops[1];
                Check.Equal("invariant", broken.GetProperty("kind").GetString(), "kind");
                Check.Equal("invariant i <= 5", broken.GetProperty("text").GetString(), "text");
                Check.Equal("not-kept", broken.GetProperty("fails").GetString(), "which part failed");
                Check.Equal("decreases", loops[2].GetProperty("kind").GetString(), "kind of the last");
                Check.True(!loops[2].TryGetProperty("fails", out _), "a proved line names no failure");
            }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using CliKit kit = CliKit.Open(row.Folder);
                await kit.WriteAsync("count.agni", Counting, cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, ["verify", "count.agni", .. row.Options]).ConfigureAwait(false);
                row.CheckResult(result);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task Verify_save_writes_a_test_for_a_broken_invariant_like_other_broken_results(CancellationToken cancellationToken)
    {
        const string After =
            "fn after(n: Int) -> Int\n    requires n >= 0 and n <= 100\n{\n    var i = 0\n    var t = 0\n    while i < n\n"
            + "        invariant 0 <= i and i <= n\n        invariant t <= 2\n        decreases n - i\n    {\n        i += 1\n        t += 1\n    }\n    return 100 / (n - 50)\n}\n";
        const string InTest =
            "test \"loop in a test\" {\n    var x = 0\n    var i = 0\n    while i < 20\n        invariant 0 <= i and i <= 20\n        invariant x <= 10\n        decreases 20 - i\n    {\n"
            + "        x += 1\n        i += 1\n    }\n    assert x == 20\n}\n";
        (string File, string Source, string Line, string? Saved)[] rows =
        [
            ("after.agni", After, "Broken    after  invariant t <= 2\n          is not kept when run with n = 50\n", "test \"after verify failing input\" {\n    let _ = after(50)\n}\n"),
            ("intest.agni", InTest, "Broken    test \"loop in a test\"  invariant x <= 10\n          is not kept when test \"loop in a test\" is run\n", null),
        ];
        using CliKit kit = CliKit.Open("d376-save-invariant");
        foreach ((string file, string source, string line, string? saved) in rows)
        {
            await kit.WriteAsync(file, source, cancellationToken).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", file, "--save").ConfigureAwait(false);
            Check.Equal(1, result.ExitCode, "a Broken invariant fails verify. " + result.Error);
            Check.Contains(line, result.Output);
            Check.Contains("2 of 3 loop promises proved, 1 broken", result.Output);
            string after = await File.ReadAllTextAsync(Path.Combine(kit.Folder, file), cancellationToken).ConfigureAwait(false);
            Check.Equal(source + (saved is null ? string.Empty : "\n" + saved), after, saved is null ? "the test is already in the file, so nothing is added" : "the failing case is saved as a test");
        }
    }
}
