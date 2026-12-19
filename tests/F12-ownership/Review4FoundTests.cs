using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.Ownership.OwnershipKit;

namespace Agni.Tests.Ownership;

internal static class Review4FoundTests
{
    private const string Bump = "fn g(mut n: Int) -> Int {\n    n += 100\n    return 5\n}\n\n";

    private const string Point = "record P {\n    a: Int\n}\n\n";

    [Test(FullGate = true)]
    private static Task A_field_assignment_keeps_every_change_its_value_made_through_mut(CancellationToken cancellationToken) =>
        RunsAsync(
            "r4fieldorder",
            "record P {\n    c: Int\n    a: Int\n}\n\n" + Bump
            + "fn main() {\n    var p = P(c: 1, a: 2)\n    p.a = g(mut p.c)\n    print(\"{p}\")\n    p.a += g(mut p.c)\n    print(\"{p}\")\n}\n",
            "P(c: 101, a: 5)\nP(c: 201, a: 10)\n",
            cancellationToken);

    [Test(FullGate = true)]
    private static Task A_nested_field_assignment_keeps_changes_to_the_other_fields(CancellationToken cancellationToken) =>
        RunsAsync(
            "r4nestedfield",
            "record S {\n    y: Int\n    x: Int\n}\n\nrecord P {\n    a: Int\n    c: S\n}\n\n" + Bump
            + "fn main() {\n    var p = P(a: 1, c: S(y: 2, x: 3))\n    p.c.x = g(mut p.a)\n    print(\"{p}\")\n    p.c.x += g(mut p.c.y)\n    print(\"{p}\")\n}\n",
            "P(a: 101, c: S(y: 2, x: 5))\nP(a: 101, c: S(y: 102, x: 10))\n",
            cancellationToken);

    [Test(FullGate = true)]
    private static async Task A_field_passed_with_mut_and_changed_again_in_a_later_argument_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith(
            Point + Bump + "fn f(mut n: Int, k: Int) {\n    n += k\n}\n\n"
            + "fn main() {\n    var p = P(a: 1)\n    f(mut p.a, g(mut p.a))\n    print(\"{p}\")\n}\n",
            DiagnosticCodes.TwoChangesAtOnce);
    }

    [Test(FullGate = true)]
    private static async Task A_mut_fn_on_a_field_changed_again_in_its_argument_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith(
            "record C {\n    n: Int\n\n    mut fn add(k: Int) {\n        n += k\n    }\n}\n\nrecord H {\n    c: C\n}\n\n" + Bump
            + "fn main() {\n    var h = H(c: C(n: 1))\n    mut h.c.add(g(mut h.c.n))\n    print(\"{h}\")\n}\n",
            DiagnosticCodes.TwoChangesAtOnce);
    }

    [Test(FullGate = true)]
    private static async Task A_variable_changed_twice_in_one_call_or_assignment_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string head = Point + Bump + "fn f(mut n: Int, k: Int) {\n    n += k\n}\n\nfn h(mut p: P) -> Int {\n    p.a += 100\n    return 5\n}\n\n";
        foreach (string line in new[] { "f(mut x, g(mut x))", "x += g(mut x)", "p.a += h(mut p)", "p.a = h(mut p)", "p.a = g(mut p.a)" })
        {
            Diagnostic error = RejectedWith(head + "fn main() {\n    var x = 1\n    var p = P(a: 1)\n    " + line + "\n    print(\"{x} {p}\")\n}\n", DiagnosticCodes.TwoChangesAtOnce);
            Check.True(error.Message.Contains("separate lines", StringComparison.Ordinal), line + ": " + error.Message);
        }
    }

    [Test(FullGate = true)]
    private static async Task Changing_a_field_after_freezing_it_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Head = "record S {\n    x: Int\n}\n\nrecord R {\n    c: S\n    d: Int\n}\n\n";
        foreach (string change in new[] { "r.c.x = 5", "r.c = S(x: 2)", "r = R(c: S(x: 3), d: 4)" })
        {
            RejectedWith(
                Head + "fn main() {\n    var r = R(c: S(x: 1), d: 2)\n    let f = frozen r.c\n    " + change + "\n    print(\"{f} {r}\")\n}\n",
                DiagnosticCodes.ChangedAfterFrozen);
        }

        CheckedFile other = CheckText(Head + "fn main() {\n    var r = R(c: S(x: 1), d: 2)\n    let f = frozen r.c\n    r.d = 5\n    print(\"{f} {r}\")\n}\n");
        Accepted(other);
    }

    [Test(FullGate = true)]
    private static async Task Frozen_without_effect_is_rejected_with_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string made in new[] { "let a = 1\n    let b = frozen a", "let b = frozen 5", "var a = 1\n    let b = frozen frozen a" })
        {
            Diagnostic error = BodyRejectedWith("    " + made + "\n    print(\"{b}\")", DiagnosticCodes.FrozenWithoutEffect);
            Check.True(error.Fixes.Count == 1 && error.Fixes[0].IsMachineSafe, made + ": one machine-safe fix that removes 'frozen'");
        }

        Accepted(CheckBody("    var a = 1\n    let b = frozen a\n    print(\"{b}\")"));
    }
}
