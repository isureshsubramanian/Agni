using Agni.Obligations;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class Review16ProverTests
{
    [Test(FullGate = true)]
    private static Task Unsupported_operation_diagnostics(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("arithmetic after print", Whole_number_arithmetic_after_printing_text_is_not_blamed_on_text),
                ("operation-specific reasons", Each_operation_the_prover_does_not_follow_names_its_own_reason),
                ("function value location", Verify_names_a_function_value_by_where_it_is_made),
            ],
            cancellationToken);

    private static async Task Whole_number_arithmetic_after_printing_text_is_not_blamed_on_text(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn main() {\n    let a = [1, 2].length\n    print(\"a is {a}\")\n    print(\"{(5 & a) + ~a}\")\n    print(\"{a + 1}\")\n}\n",
            cancellationToken);
        IReadOnlyList<OverflowVerdict> overflows = Overflows(report, "main");
        Check.Equal(2, overflows.Count, "two additions");
        foreach (OverflowVerdict overflow in overflows)
        {
            Check.True(!overflow.Reason.Contains("decimals or text", StringComparison.Ordinal), "a whole-number addition is not about decimals or text: " + overflow.Reason);
        }

        Check.True(overflows[0].Proved, "(5 & a) + ~a with a == 2 fits: " + overflows[0].Reason);
        Check.True(overflows[1].Proved, "a + 1 with a == 2 fits: " + overflows[1].Reason);
    }

    private static async Task Each_operation_the_prover_does_not_follow_names_its_own_reason(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn grown() -> Int\n    ensures result == 3\n{\n    var s = Set([1, 2])\n    mut s.add(3)\n    return s.length\n}\n\n"
            + "fn main() {\n    let k = [1, 2, 3].length\n    let g = fn(x: Int) -> Int { return x + k }\n    print(\"{g(1)} {grown()}\")\n}\n",
            cancellationToken);
        NotSure(report, "grown", "ensures result == 3", Limits.SetChanged);
        string reasons = string.Join("\n", report.Overflows.Select(static o => o.Function + ": " + o.Reason));
        Check.True(!reasons.Contains("decimals or text", StringComparison.Ordinal), "no reason blames decimals or text:\n" + reasons);
        Check.Contains(Limits.Captured, reasons);
    }

    private static async Task Verify_names_a_function_value_by_where_it_is_made(CancellationToken cancellationToken)
    {
        const string Source =
            "fn apply(f: fn(Int) -> Int, v: Int) -> Int {\n    return f(v)\n}\n\n"
            + "fn main() {\n    let k = [1, 2, 3].length\n    let g = fn(x: Int) -> Int { return x + k }\n    let h = fn(x: Int) -> Int { return x + 1 }\n    print(\"{apply(g, 4)} {apply(h, 4)}\")\n}\n";
        using CliKit kit = CliKit.Open("f19-verify-function-values");
        await kit.WriteAsync("values.agni", Source, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "values.agni").ConfigureAwait(false);
        Check.Contains("the function value made on line 7  '+' at line 7", result.Output);
        Check.Contains("the function value made on line 8  '+' at line 8", result.Output);
        Check.True(!result.Output.Contains('$', StringComparison.Ordinal), "no internal name is shown:\n" + result.Output);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "verify", "values.agni", "--json").ConfigureAwait(false);
        Check.True(!json.Output.Contains('$', StringComparison.Ordinal), "no internal name in JSON either:\n" + json.Output);
        ProcessResult saved = await kit.AgniAsync(cancellationToken, "verify", "values.agni", "--save").ConfigureAwait(false);
        Check.Contains("a test cannot call the function value made on line 8 by name", saved.Output);
        Check.True(!saved.Output.Contains("bug in agni", StringComparison.Ordinal), "a Broken function value is no agni bug:\n" + saved.Output);
        Check.Equal(Source, await File.ReadAllTextAsync(Path.Combine(kit.Folder, "values.agni"), cancellationToken).ConfigureAwait(false), "nothing is saved for a function value");
    }

    [Test(FullGate = true)]
    private static Task Bit_operation_proof_and_replay(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("bounded addition", An_addition_of_bit_results_that_fits_is_proved),
                ("counterexample replay", A_function_with_inputs_and_bit_results_is_still_tried_and_replayed),
            ],
            cancellationToken);

    private static async Task An_addition_of_bit_results_that_fits_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn main() {\n    let a = [1, 2].length\n    let s = Set([a, 3])\n    print(\"{s} {(7 & a) + ~a}\")\n}\n",
            cancellationToken);
        OverflowVerdict overflow = Overflows(report, "main").Single();
        Check.True(overflow.Proved, "(7 & a) + ~a with a == 2 fits: " + overflow.Reason);
    }

    private static async Task A_function_with_inputs_and_bit_results_is_still_tried_and_replayed(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f19-verify-bits-broken");
        await kit.WriteAsync("bits.agni", "fn f(x: Int) -> Int {\n    let y = x & 1\n    return y + x\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "bits.agni").ConfigureAwait(false);
        Check.Contains("f  '+' at line 3, column 14 cannot overflow", result.Output);
        Check.True(
            result.Output.Contains("Broken    f  '+'", StringComparison.Ordinal) || result.Output.Contains("the candidate inputs x = ", StringComparison.Ordinal),
            "a function with inputs is still tried, so its case is replayed:\n" + result.Output);
    }
}
