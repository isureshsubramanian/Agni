using System.Text.Json;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;

namespace Agni.Tests.Refinement;

internal static class RefinementSheetTests
{
    private const string Refines = "refines simple_sum\n\n";
    private static readonly string Intent = new string('/', 2) + " Returns the requested count.\n";
    private static readonly string Function = Intent + "pub fn sum_to(n: Int) -> Int { return n }\n";
    private static readonly string Simple = Intent + """
        pub fn sum_to(n: Int) -> Int
            requires n >= 0
            ensures result >= 0
        {
            return n
        }
        """;

    [Test]
    private static Task Sheet_shows_inheritance_and_twin_verdicts(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("proved with inherited requirements and guarantees", token => SheetAsync(Function, "Proved", token)),
                ("broken with replayed inputs", token => SheetAsync(Function.Replace("return n", "return 0"), "Broken", token)),
                ("open after a loop", token => SheetAsync(Function.Replace("return n", "while false {}\n    return n"), "not sure", token)),
            ], cancellationToken);

    [Test]
    private static Task Lock_requires_approval_of_refinement_changes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("add", token => LockAsync("", Refines, "AGNI3041", "added", token)),
                ("remove", token => LockAsync(Refines, "", "AGNI3042", "removed", token)),
                ("change", token => LockAsync(Refines, "refines other_sum\n\n", "AGNI3040", "changed", token)),
            ], cancellationToken);

    private static async Task SheetAsync(string implementation, string verdict, CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("refinement-sheet");
        await kit.WriteAsync("simple_sum.agni", Simple, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("fast.agni", Refines + implementation + "\nfn private_fn() {}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult text = await kit.AgniAsync(cancellationToken, "contracts", "fast.agni").ConfigureAwait(false);
        Check.Equal(0, text.ExitCode, text.Output + text.Error);
        Check.Equal("refines simple_sum", text.Output.Split('\n')[0]);
        Check.Contains("requires n >= 0 (from simple_sum)", text.Output);
        Check.Contains("ensures result >= 0 (from simple_sum)", text.Output);
        Check.Contains($"gives the same answers as simple_sum.sum_to ({verdict})", text.Output);

        ProcessResult structured = await kit.AgniAsync(cancellationToken, "contracts", "fast.agni", "--json").ConfigureAwait(false);
        using JsonDocument json = JsonDocument.Parse(structured.Output);
        Check.Equal("simple_sum", json.RootElement.GetProperty("refines").GetString());
        JsonElement functions = json.RootElement.GetProperty("functions");
        JsonElement twin = functions[0].GetProperty("twin");
        Check.Equal(verdict, twin.GetProperty("verdict").GetString());
        Check.Equal(verdict != "Proved", twin.TryGetProperty("runtimeNote", out _));
        Check.Equal(verdict != "Proved", text.Output.Contains("not checked while the program runs", StringComparison.Ordinal));
        Check.Equal(verdict == "Broken", twin.TryGetProperty("broken", out _));
        Check.Equal("simple_sum", functions[0].GetProperty("promises")[0].GetProperty("inheritedFrom").GetString());
        Check.True(!functions[1].TryGetProperty("twin", out _), "private functions have no twin");
    }

    private static async Task LockAsync(string before, string after, string code, string change, CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("refinement-lock");
        await kit.WriteAsync("simple_sum.agni", Simple, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("other_sum.agni", Simple, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("fast.agni", before + Function, cancellationToken).ConfigureAwait(false);
        ProcessResult approved = await kit.AgniAsync(cancellationToken, "contracts", "fast.agni", "--approve").ConfigureAwait(false);
        Check.Equal(0, approved.ExitCode, approved.Output + approved.Error);

        await kit.WriteAsync("fast.agni", after + Function, cancellationToken).ConfigureAwait(false);
        ProcessResult refused = await kit.AgniAsync(cancellationToken, "check", "fast.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, refused.ExitCode, refused.Output + refused.Error);
        using JsonDocument json = JsonDocument.Parse(refused.Output);
        JsonElement diagnostic = json.RootElement.GetProperty("diagnostics").EnumerateArray()
            .Single(d => d.GetProperty("severity").GetString() == "error");
        Check.Equal(code, diagnostic.GetProperty("code").GetString());
        Check.Contains("refinement", diagnostic.GetProperty("message").GetString()!);

        approved = await kit.AgniAsync(cancellationToken, "contracts", "fast.agni", "--approve").ConfigureAwait(false);
        Check.Equal(0, approved.ExitCode, approved.Output + approved.Error);
        Check.Contains(change + " refinement", approved.Output);
        ProcessResult accepted = await kit.AgniAsync(cancellationToken, "check", "fast.agni").ConfigureAwait(false);
        Check.Equal(0, accepted.ExitCode, accepted.Output + accepted.Error);
    }
}
