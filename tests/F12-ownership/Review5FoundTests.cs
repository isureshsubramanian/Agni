using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Ownership;

internal static class Review5FoundTests
{
    private const string Bump = "fn g(mut n: Int) -> Int {\n    n += 100\n    return 5\n}\n\n";

    private const string Take = "record P {\n    a: Int\n}\n\nfn take(owned p: P) -> Int {\n    return p.a * 10\n}\n\n"
        + "fn takei(owned n: Int) -> Int {\n    return n * 10\n}\n\nfn f(mut n: Int, k: Int) {\n    n += k\n}\n\n";

    [Test(FullGate = true)]
    private static async Task A_plain_variable_assigned_from_a_call_that_changes_it_is_refused_like_a_field(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith(
            "record P {\n    a: Int\n}\n\n" + Bump + "fn main() {\n    var p = P(a: 1)\n    p.a = g(mut p.a)\n    print(\"{p}\")\n}\n",
            DiagnosticCodes.TwoChangesAtOnce);
        RejectedWith(
            Bump + "fn main() {\n    var x = 1\n    x = g(mut x)\n    print(\"{x}\")\n}\n",
            DiagnosticCodes.TwoChangesAtOnce);
    }

    [Test(FullGate = true)]
    private static async Task Handing_over_inside_a_call_that_changes_the_same_value_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string line in new[] { "f(mut x, takei(owned x))", "f(mut p.a, take(owned p))" })
        {
            CheckedFile file = CheckText(Take + "fn main() {\n    var p = P(a: 1)\n    var x = 2\n    " + line + "\n    p = P(a: 5)\n    x = 7\n    print(\"{p} {x}\")\n}\n");
            Check.True(
                file.AllDiagnostics.Count() == 1
                && file.AllDiagnostics.First().Code is "AGNI2605" or "AGNI2604",
                line + ": the value is handed over while the same call changes it (D-222); got:\n" + DiagnosticText.Format(file.AllDiagnostics));
        }
    }

    [Test(FullGate = true)]
    private static async Task A_bare_mut_call_inside_a_record_changes_a_frozen_field_and_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith(
            "record S {\n    x: Int\n\n    mut fn inc() {\n        x += 1\n    }\n}\n\n"
            + "record R {\n    c: S\n    d: Int\n\n    mut fn bump_c() {\n        mut c.inc()\n    }\n\n"
            + "    mut fn freeze_then() {\n        let f = frozen c\n        mut bump_c()\n        print(\"{f} {c}\")\n    }\n}\n\n"
            + "fn main() {\n    var r = R(c: S(x: 1), d: 2)\n    mut r.freeze_then()\n    print(\"{r}\")\n}\n",
            DiagnosticCodes.ChangedAfterFrozen);
    }

    [Test(FullGate = true)]
    private static async Task Frozen_on_a_parameter_or_a_loop_value_has_no_effect_and_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string function in new[]
        {
            "fn f(n: Int) -> Int {\n    let b = frozen n\n    return b\n}\n",
            "fn f(k: Int) -> Int {\n    var t = 0\n    for i in 0..k {\n        let b = frozen i\n        t += b\n    }\n\n    return t\n}\n",
            "fn f(k: Int) -> Int {\n    let b = frozen -5\n    return b + k\n}\n",
        })
        {
            Diagnostic error = RejectedWith(function + "\nfn main() {\n    print(\"{f(1)}\")\n}\n", DiagnosticCodes.FrozenWithoutEffect);
            Check.True(error.Fixes.Count == 1 && error.Fixes[0].IsMachineSafe, function + ": one machine-safe fix");
        }
    }

    [Test(FullGate = true)]
    private static async Task Frozen_on_a_written_none_reports_no_effect_not_an_unknown_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("    let x: Int? = frozen None\n    print(\"{x}\")", DiagnosticCodes.FrozenWithoutEffect);
    }
}
