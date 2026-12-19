using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Diagnostics;

internal static class Review2FoundTests
{
    [Test(FullGate = true)]
    private static async Task A_machine_safe_parameter_rename_also_renames_the_named_arguments(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f(Total: Int) -> Int {\n    return Total\n}\n\nfn main() {\n    print(\"{f(Total: 3)}\")\n}\n");
        Check.Equal("AGNI2016", Codes(file), "one name-style error");
        string fixedText = ApplySafeFixes(file);
        Accepted(CheckText(fixedText));
    }

    [Test(FullGate = true)]
    private static async Task D172_let_underscore_in_front_of_an_if_that_gives_nothing_is_AGNI2023_with_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    let ready = true\n    let _ = if ready { print(\"go\") } else { print(\"wait\") }");
        Diagnostic d = Only(file, DiagnosticCodes.NothingToIgnore);
        Check.True(d.Fixes.Single().IsMachineSafe, "removing 'let _ = ' keeps the meaning");
        string fixedText = ApplySafeFixes(file);
        Accepted(CheckText(fixedText));
    }
}
