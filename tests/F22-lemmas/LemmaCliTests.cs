using System.Text.Json;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Lemmas;

internal static class LemmaCliTests
{
    private const string Holed =
        "lemma l(n: Int)\n    requires n >= 0\n    ensures n * 2 == n + n\n{\n    if n > 3 {\n        let m = n - 1\n        ??\n    }\n}\n\nfn main() {\n    l(4)\n    print(\"done\")\n}\n";

    [Test(Smoke = true)]
    private static async Task Verify_reports_lemma_proof_steps_in_text_and_JSON(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("proved sample", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f22-verify");
                await kit.WriteAsync("double.agni", await LemmaKit.SampleAsync("fast-equals-simple", rowToken).ConfigureAwait(false), rowToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(rowToken, "verify", "double.agni").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "exit code. " + result.Error);
                Check.Contains("Proved    same_double  ensures slow_double(n) == n * 2\n", result.Output);
                Check.Contains("Proved    fast_double  ensures result == slow_double(n)\n", result.Output);
                Check.Contains("Proved    fast_double  lemma call same_double(n)\n", result.Output);
                Check.Contains("2 of 2 proof steps proved", result.Output);
            }),
            ("hole in text", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f22-hole");
                await kit.WriteAsync("hole.agni", Holed, rowToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(rowToken, "verify", "hole.agni").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "a hole does not fail the command. " + result.Error);
                Check.Contains(
                    "not sure  l  hole ?? at line 7, column 9\n          goal: n * 2 == n + n\n          known: n >= 0\n          known: n > 3\n          known: m == n - 1\n",
                    result.Output);
                Check.Contains("warning AGNI3184: Proof hole in lemma 'l'.", result.Output + result.Error);
            }),
            ("proof steps in JSON", static async rowToken =>
            {
                using CliKit kit = CliKit.Open("f22-json");
                await kit.WriteAsync("hole.agni", Holed, rowToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(rowToken, "verify", "hole.agni", "--json").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, "exit code. " + result.Error);
                using JsonDocument document = JsonDocument.Parse(result.Output);
                JsonElement steps = document.RootElement.GetProperty("proofSteps");
                JsonElement hole = steps.EnumerateArray().Single(static s => s.GetProperty("kind").GetString() == "hole");
                Check.Equal("not sure", hole.GetProperty("verdict").GetString(), "verdict");
                Check.Equal("n * 2 == n + n", hole.GetProperty("goal")[0].GetString(), "goal");
                Check.Equal(3, hole.GetProperty("known").GetArrayLength(), "known facts");
                Check.Equal(7, hole.GetProperty("line").GetInt32(), "line");
            }),
        ];
        foreach (var row in scenarios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task Running_a_file_with_a_hole_prints_its_output(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f22-hole-run");
        await kit.WriteAsync("hole.agni", Holed, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "hole.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code. " + result.Error);
        Check.Equal("done\n", result.Output, "output");
    }

    [Test(Smoke = true)]
    private static async Task Code_that_runs_cannot_use_a_proof_file(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f22-proof-file");
        await kit.WriteAsync("sums.proof.agni", "lemma twice(n: Int)\n    ensures n * 2 == n + n\n{\n}\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("app.agni", "use sums\n\nfn main() {\n    print(\"hi\")\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "app.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Contains("error AGNI3187: 'sums' is the proof file sums.proof.agni", result.Output + result.Error);
        ProcessResult proof = await kit.AgniAsync(cancellationToken, "check", "sums.proof.agni").ConfigureAwait(false);
        Check.Equal(0, proof.ExitCode, "the proof file checks on its own. " + proof.Output);
    }

    [Test]
    private static async Task Lemmas_are_left_out_of_the_contract_sheet_and_the_approval_lock(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f22-sheet");
        string text = await LemmaKit.SampleAsync("fast-equals-simple", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("double.agni", text, cancellationToken).ConfigureAwait(false);
        ProcessResult sheet = await kit.AgniAsync(cancellationToken, "contracts", "double.agni").ConfigureAwait(false);
        Check.Equal(0, sheet.ExitCode, "the sheet is listed. " + sheet.Error);
        Check.True(!sheet.Output.Contains("same_double", StringComparison.Ordinal), "the lemma is not on the sheet: " + sheet.Output);
        Check.Contains("fast_double", sheet.Output);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "contracts", "double.agni", "--json").ConfigureAwait(false);
        Check.True(!json.Output.Contains("same_double", StringComparison.Ordinal), "the lemma is not in the JSON sheet");
        await kit.WriteAsync("double.baseline.json", json.Output, cancellationToken).ConfigureAwait(false);
        ProcessResult approved = await kit.AgniAsync(cancellationToken, "check", "double.agni").ConfigureAwait(false);
        Check.Equal(0, approved.ExitCode, "the approved file checks. " + approved.Output + approved.Error);
        await kit.WriteAsync("double.agni", text.Replace("    ensures slow_double(n) == n * 2\n", "    ensures slow_double(n) == n + n\n", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult changed = await kit.AgniAsync(cancellationToken, "check", "double.agni").ConfigureAwait(false);
        Check.Equal(0, changed.ExitCode, "a changed lemma needs no new approval. " + changed.Output + changed.Error);
    }
}
