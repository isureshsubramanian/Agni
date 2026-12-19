using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Ownership;

internal static class BareMutCallTests
{
    private const string Counter =
        "record Counter {\n    count: Int\n\n    mut fn bump() {\n        count += 1\n    }\n\n    mut fn twice() {\n        bump()\n    }\n}\n";

    private const string Marked =
        "record Counter {\n    count: Int\n\n    mut fn bump() {\n        count += 1\n    }\n\n    mut fn add(n: Int) {\n        count += n\n    }\n\n"
        + "    mut fn twice() {\n        mut bump()\n        mut bump()\n    }\n\n    mut fn many(n: Int) {\n        mut add(n)\n        mut twice()\n    }\n}\n\n";

    [Test(Smoke = true)]
    private static async Task A_bare_call_to_a_mut_fn_inside_a_mut_fn_is_refused_with_a_safe_fix_that_adds_mut(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(Counter);
        Diagnostic refused = Only(file, DiagnosticCodes.MutMissingAtCall);
        Check.Equal(9, refused.Location.Start.Line, "the bare call's line");
        Check.Contains("'bump'", refused.Message);
        Check.True(refused.Fixes.Single().IsMachineSafe, "adding mut is safe");
        string fixedText = ApplySafeFixes(file);
        Check.Contains("        mut bump()", fixedText);
        Accepted(CheckText(fixedText));
    }

    [Test]
    private static async Task A_marked_call_to_a_mut_fn_inside_a_mut_fn_is_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(Marked + "fn main() {\n    var c = Counter(count: 0)\n    mut c.many(2)\n    print(\"{c.count}\")\n}\n"));
    }

    [Test]
    private static async Task A_marked_call_inside_a_function_that_is_not_a_mut_fn_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = "record Counter {\n    count: Int\n\n    mut fn bump() {\n        count += 1\n    }\n\n    fn look() {\n        mut bump()\n    }\n}\n";
        Diagnostic refused = RejectedWith(text, DiagnosticCodes.CannotChange);
        Check.Equal(9, refused.Location.Start.Line, "the call's line");
        Check.Contains("only another 'mut fn'", refused.Message);
    }

    [Test(Smoke = true)]
    private static Task A_mut_call_inside_a_mut_fn_keeps_its_change_both_ways(CancellationToken cancellationToken) =>
        OwnershipKit.RunsAsync(
            "barebump",
            Marked + "fn main() {\n    var c = Counter(count: 0)\n    mut c.bump()\n    mut c.many(5)\n    mut c.twice()\n    print(\"{c.count}\")\n    print(\"{c}\")\n}\n",
            "10\nCounter(count: 10)\n",
            cancellationToken);
}
