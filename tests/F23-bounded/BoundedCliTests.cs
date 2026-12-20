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
    private static async Task Verify_reports_the_bound_in_text_and_JSON_when_requested(CancellationToken cancellationToken)
    {
        string countdown = await BoundedKit.SampleAsync("countdown", cancellationToken).ConfigureAwait(false);
        const string BoundedAsserts =
            "fn always_ok(x: Int) -> Int\n    requires x > 5\n{\n    assert x > 3\n    return x\n}\n\n"
            + "fn tally(a: Int, b: Int, n: Int) -> Int\n    requires a * b == 1 and a > 0 and n >= 0 and n <= 100\n{\n    var left = n\n    var done = 0\n    while left > 0 {\n        left = left - 1\n        done = done + a\n        assert left + done == n\n    }\n    return done\n}\n\n"
            + "fn open_assert(a: Int, b: Int) -> Int\n    requires a >= 1 and a <= 1000 and b >= 1 and b <= 1000\n{\n    assert a * a != 2 * b * b\n    return a\n}\n";
        const string OnlyBoundedAssert =
            "fn balanced(n: Int) -> Int\n    requires n >= 0 and n <= 100\n{\n    var left = n\n    var done = 0\n    while left > 0 {\n        left = left - 1\n        done = done + 1\n        assert left + done == n\n    }\n    return done\n}\n";
        (string Label, string Folder, string File, string Source, string[] Options, Action<ProcessResult> CheckResult)[] rows =
        [
            ("bounded text", "f23-verify", "countdown.agni", countdown, ["--bounded", "8"], static result =>
            {
                Check.Equal(0, result.ExitCode, "an unproved promise never fails the command (D-26). " + result.Error);
                Check.Contains("countdown.agni: 1 of 2 promises proved, 1 bounded; 1 of 1 arithmetic check proved.\nBound: loops followed up to 8 times, recursive calls up to 8 deep.\n", result.Output);
                Check.Contains("Bounded 8   count_down  ensures result == 0\n          no input breaks it while each loop runs at most 8 times;", result.Output);
            }),
            ("bounded JSON", "f23-verify-json", "countdown.agni", countdown, ["--bounded", "6", "--json"], static result =>
            {
                Check.Equal(0, result.ExitCode, "exit code");
                using JsonDocument document = JsonDocument.Parse(result.Output);
                Check.Equal(6, document.RootElement.GetProperty("bound").GetInt32(), "the bound of the run");
                JsonElement ensures = document.RootElement.GetProperty("promises")[1];
                Check.Equal("Bounded", ensures.GetProperty("verdict").GetString(), "verdict");
                Check.Equal(6, ensures.GetProperty("bound").GetInt32(), "bound");
                JsonElement requires = document.RootElement.GetProperty("promises")[0];
                Check.True(!requires.TryGetProperty("bound", out _), "a Proved promise states no bound");
            }),
            ("plain text", "f23-verify-plain", "countdown.agni", countdown, [], static result =>
            {
                Check.True(!result.Output.Contains("Bounded", StringComparison.Ordinal) && !result.Output.Contains("Bound:", StringComparison.Ordinal), "no bound without --bounded: " + result.Output);
            }),
            ("bounded assert text", "f23-verify-asserts", "asserts.agni", BoundedAsserts, ["--bounded", "4"], static result =>
            {
                Check.Equal(0, result.ExitCode, "a Bounded assert exits 0. " + result.Error);
                Check.Contains("; 1 of 3 asserts proved, 1 bounded.", result.Output);
                Check.Contains("Proved    always_ok  assert x > 3 at line 4, column 5\n", result.Output);
                Check.Contains("Bounded 4   tally  assert left + done == n at line 16, column 9\n          no input breaks it while each loop runs at most 4 times; beyond that bound it is not proved, and it is still checked when the program runs\n", result.Output);
                Check.Contains("not sure  open_assert  assert a * a != 2 * b * b at line 24, column 5\n", result.Output);
            }),
            ("bounded assert JSON", "f23-verify-asserts-json", "asserts.agni", BoundedAsserts, ["--bounded", "4", "--json"], static result =>
            {
                Check.Equal(0, result.ExitCode, "exit code");
                using JsonDocument document = JsonDocument.Parse(result.Output);
                Check.Equal(false, document.RootElement.GetProperty("allProved").GetBoolean(), "Bounded assert is not Proved");
                JsonElement asserts = document.RootElement.GetProperty("asserts");
                Check.Equal(3, asserts.GetArrayLength(), "three asserts");
                Check.Equal("Proved", asserts[0].GetProperty("verdict").GetString(), "Proved assert verdict");
                Check.True(!asserts[0].TryGetProperty("bound", out _), "a Proved assert states no bound");
                Check.Equal("Bounded", asserts[1].GetProperty("verdict").GetString(), "Bounded assert verdict");
                Check.Equal(4, asserts[1].GetProperty("bound").GetInt32(), "Bounded assert bound");
                Check.Contains("no input breaks it while each loop runs at most 4 times", asserts[1].GetProperty("reason").GetString()!);
                Check.Equal("not sure", asserts[2].GetProperty("verdict").GetString(), "not sure assert verdict");
                Check.True(!asserts[2].TryGetProperty("bound", out _), "a not sure assert states no bound");
            }),
            ("bounded assert fails all-proved", "f23-verify-asserts-strict", "balanced.agni", OnlyBoundedAssert, ["--bounded", "4", "--all-proved"], static result =>
            {
                Check.Equal(1, result.ExitCode, "a Bounded assert fails --all-proved");
                Check.Contains("; 0 of 1 assert proved, 1 bounded.", result.Output);
                Check.Contains("Not everything is Proved, so --all-proved fails.", result.Output);
            }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using CliKit kit = CliKit.Open(row.Folder);
                await kit.WriteAsync(row.File, row.Source, cancellationToken).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(cancellationToken, ["verify", row.File, .. row.Options]).ConfigureAwait(false);
                row.CheckResult(result);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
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
