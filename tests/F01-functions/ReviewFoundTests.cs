using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class ReviewFoundTests
{
    [Test(FullGate = true)]
    private static Task Smallest_int_method_call_regressions(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("smallest Int method call sign", Smallest_int_literal_with_a_method_call_never_flips_its_sign),
                ("smallest Int method call execution parity", Smallest_int_literal_with_a_method_call_matches_the_compiled_program),
            ],
            cancellationToken);

    private static async Task Smallest_int_literal_with_a_method_call_never_flips_its_sign(CancellationToken cancellationToken)
    {
        const string Source = "fn main() {\n    let a = -9223372036854775808.to_float()\n    print(\"{a}\")\n}\n";
        CheckedFile file = CheckText(Source);
        if (file.HasErrors)
        {
            Check.True(
                file.AllDiagnostics.Any(d => d.Code == DiagnosticCodes.WholeNumberTooBig.Code),
                "a refusal must be the 'does not fit in 64 bits' error:\n" + DiagnosticText.Format(file.AllDiagnostics));
            return;
        }

        CoreKit.Run run = await CoreKit.RunAsync(Source, cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal("-9.223372036854776e18\n", run.Output, "a negative number converted to a decimal stays negative");
    }

    private static async Task Smallest_int_literal_with_a_method_call_matches_the_compiled_program(CancellationToken cancellationToken)
    {
        const string Source = "fn main() {\n    print(\"{-9223372036854775808.to_float()}\")\n}\n";
        CheckedFile file = CheckText(Source);
        if (file.HasErrors)
        {
            return;
        }

        CoreKit.Run run = await CoreKit.RunAsync(Source, cancellationToken).ConfigureAwait(false);
        Check.DoesNotContain("\n9.2", "\n" + run.Output);
        ProcessResult compiled = await CodeGenKit.RunSourceAsync("review-min-literal", Source, cancellationToken).ConfigureAwait(false);
        Check.Equal(run.Output, compiled.Output, "compiled and interpreted output");
        Check.Equal("-9.223372036854776e18\n", compiled.Output, "compiled output");
    }

    [Test(FullGate = true)]
    private static Task Discarded_if_value_regressions(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("discard fix for a valueless if", Let_underscore_of_an_if_that_gives_nothing_is_AGNI2023_with_a_safe_fix),
                ("discard of an if with a returning branch", Let_underscore_of_an_if_with_a_return_branch_and_a_nothing_branch_is_AGNI2023),
            ],
            cancellationToken);

    private static async Task Let_underscore_of_an_if_that_gives_nothing_is_AGNI2023_with_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Source = "fn main() {\n    let ready = true\n    let _ = if ready { print(\"go\") } else { print(\"wait\") }\n}\n";
        Diagnostic d = RejectedWith(Source, DiagnosticCodes.NothingToIgnore);
        Check.True(d.Fixes.Count == 1 && d.Fixes[0].IsMachineSafe, "D-172: the same machine-safe fix as D-163");
        string fixedText = ApplySafeFixes(CheckText(Source));
        Check.Equal("fn main() {\n    let ready = true\n    if ready { print(\"go\") } else { print(\"wait\") }\n}\n", fixedText, "text after the fix");
        Accepted(CheckText(fixedText));
    }

    private static async Task Let_underscore_of_an_if_with_a_return_branch_and_a_nothing_branch_is_AGNI2023(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith(
            "fn main() {\n    let c = false\n    let _ = if c { return } else { print(\"a\") }\n}\n",
            DiagnosticCodes.NothingToIgnore);
    }
}
