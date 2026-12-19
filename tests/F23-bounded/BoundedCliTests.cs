using System.Text.Json;
using Agni.Lock;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Bounded;

internal static class BoundedCliTests
{
    [Test(Smoke = true)]
    private static async Task Verify_bounded_states_the_bound_in_text(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f23-verify");
        await kit.WriteAsync("countdown.agni", await BoundedKit.SampleAsync("countdown", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "countdown.agni", "--bounded", "8").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "an unproved promise never fails the command (D-26). " + result.Error);
        Check.Contains("countdown.agni: 1 of 2 promises proved, 1 bounded; 1 of 1 arithmetic check proved.\nBound: loops followed up to 8 times, recursive calls up to 8 deep.\n", result.Output);
        Check.Contains("Bounded 8   count_down  ensures result == 0\n          no input breaks it while each loop runs at most 8 times;", result.Output);
    }

    [Test]
    private static async Task Verify_bounded_json_carries_verdict_and_bound(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f23-verify-json");
        await kit.WriteAsync("countdown.agni", await BoundedKit.SampleAsync("countdown", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "countdown.agni", "--bounded", "6", "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        using JsonDocument document = JsonDocument.Parse(result.Output);
        Check.Equal(6, document.RootElement.GetProperty("bound").GetInt32(), "the bound of the run");
        JsonElement ensures = document.RootElement.GetProperty("promises")[1];
        Check.Equal("Bounded", ensures.GetProperty("verdict").GetString(), "verdict");
        Check.Equal(6, ensures.GetProperty("bound").GetInt32(), "bound");
        JsonElement requires = document.RootElement.GetProperty("promises")[0];
        Check.True(!requires.TryGetProperty("bound", out _), "a Proved promise states no bound");
    }

    [Test]
    private static async Task A_bound_above_1000_is_refused_with_a_clear_message(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f23-verify-limit");
        await kit.WriteAsync("countdown.agni", await BoundedKit.SampleAsync("countdown", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        ProcessResult refused = await kit.AgniAsync(cancellationToken, "verify", "countdown.agni", "--bounded", "1001").ConfigureAwait(false);
        Check.Equal(2, refused.ExitCode, "a bad option value is a usage error (D-267)");
        Check.Contains("--bounded needs a whole number from 1 to 1,000, for example --bounded 8, but '1001' was given.", refused.Error);
        ProcessResult largest = await kit.AgniAsync(cancellationToken, "verify", "countdown.agni", "--bounded", "1000").ConfigureAwait(false);
        Check.Equal(0, largest.ExitCode, "1,000 itself is allowed. " + largest.Error);
    }

    [Test]
    private static async Task Verify_bounded_exits_1_on_Broken_and_saves_with_save(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f23-verify-save");
        const string Source = "fn plus_three(x: Int) -> Int\n    requires x >= 0 and x <= 100\n    ensures result != 7\n{\n    var t = x\n    for i in 0..3 {\n        t = t + 1\n    }\n    return t\n}\n";
        await kit.WriteAsync("plus.agni", Source, cancellationToken).ConfigureAwait(false);
        ProcessResult plain = await kit.AgniAsync(cancellationToken, "verify", "plus.agni").ConfigureAwait(false);
        Check.Equal(0, plain.ExitCode, "without the bound nothing is Broken. " + plain.Output);
        ProcessResult broken = await kit.AgniAsync(cancellationToken, "verify", "plus.agni", "--bounded", "4", "--save").ConfigureAwait(false);
        Check.Equal(1, broken.ExitCode, "a Broken found within the bound fails verify (D-256). " + broken.Output + broken.Error);
        Check.Contains("it fails when run with x = 4", broken.Output);
        string saved = await File.ReadAllTextAsync(Path.Combine(kit.Folder, "plus.agni"), cancellationToken).ConfigureAwait(false);
        Check.Contains("plus_three verify failing input", saved);
        Check.Contains("plus_three(4)", saved);
    }

    [Test]
    private static async Task Verify_without_bounded_states_no_bound(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f23-verify-plain");
        await kit.WriteAsync("countdown.agni", await BoundedKit.SampleAsync("countdown", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "countdown.agni").ConfigureAwait(false);
        Check.True(!result.Output.Contains("Bounded", StringComparison.Ordinal) && !result.Output.Contains("Bound:", StringComparison.Ordinal), "no bound without --bounded: " + result.Output);
    }

    [Test]
    private static async Task The_sheet_states_the_bound_of_a_Bounded_promise(CancellationToken cancellationToken)
    {
        await Task.Yield();
        ContractSheet sheet = SheetBuilder.Build(Parser.Parse(new Agni.Diagnostics.SourceFile("f23.agni", Halving)), _ => Verdict.Bounded, _ => 8);
        Check.Contains("Bounded: no input breaks it while loops run at most 8 times and recursive calls nest at most 8 deep", SheetOutput.Text(sheet));
        string json = BaselineJson(sheet);
        Check.Contains("\"bound\": 8", json);
        Check.Equal(8, Approved(json).Functions[0].Promises[0].Bound ?? 0, "the baseline reads the bound back");
    }

    [Test]
    private static async Task A_smaller_bound_than_approved_is_a_lower_verdict(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new Agni.Diagnostics.SourceFile("f23.agni", Halving);
        ContractSheet Sheet(int bound) => SheetBuilder.Build(Parser.Parse(file), _ => Verdict.Bounded, _ => bound);
        Baseline approved = Approved(BaselineJson(Sheet(8)));
        IReadOnlyList<Agni.Diagnostics.Diagnostic> lower = ApprovalLock.Compare(Sheet(4), approved, file);
        Check.SameItems(["AGNI3043", "AGNI3043"], lower.Select(static d => d.Code), "both promises");
        Check.Contains("is now Bounded up to 4, but a person approved it as Bounded up to 8", lower[0].Message);
        Check.Equal(0, ApprovalLock.Compare(Sheet(8), approved, file).Count, "the same bound");
        Check.Equal(0, ApprovalLock.Compare(Sheet(16), approved, file).Count, "a larger bound needs no approval");
    }
}
