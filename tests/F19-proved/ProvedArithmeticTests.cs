using System.Globalization;
using Agni.Core;
using Agni.Kernel;
using Agni.Kernel.Second;
using Agni.Obligations;
using Agni.Prover;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class ProvedArithmeticTests
{
    [Test(Smoke = true)]
    private static Task Arithmetic_proof_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("bounded addition", Addition_with_bounds_is_proved_and_cannot_overflow),
                ("bounded operations", Bounded_arithmetic_is_proved),
                ("signed division and remainder", Signed_quotients_and_remainders_follow_runtime_rules),
                ("installments without a quotient assertion", Installments_prove_without_a_quotient_assertion),
                ("quotient probe leaves the proof its budget", A_quotient_probe_never_uses_up_the_proof_budget),
                ("same question asked once", The_same_question_is_searched_once_and_charged_each_time),
                ("Boolean search", True_and_false_values_are_proved_by_search),
            ],
            cancellationToken);

    private static async Task Addition_with_bounds_is_proved_and_cannot_overflow(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn add_fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000_000\n    ensures result == amount + 25\n    ensures result > amount\n{\n    return amount + 25\n}\n",
            cancellationToken);
        IsProved(report, "add_fee", "ensures result == amount + 25");
        IsProved(report, "add_fee", "ensures result > amount");
        AllOverflowsProved(report, "add_fee");
    }

    private static async Task Bounded_arithmetic_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckProofCases(
            [
                new("bounded subtraction",
                    "fn withdraw(balance: Int, amount: Int) -> Int\n    requires amount > 0\n    requires amount <= balance\n    ensures result >= 0\n    ensures result < balance\n{\n    return balance - amount\n}\n",
                    [
                        new("withdraw", "ensures result >= 0"),
                        new("withdraw", "ensures result < balance")
                    ], OverflowFunction: "withdraw"),
                new("fixed multiplier",
                    "fn triple(n: Int) -> Int\n    requires n >= -1000 and n <= 1000\n    ensures result == n + n + n\n    ensures result <= 3000\n{\n    let k = 3\n    return n * k\n}\n",
                    [
                        new("triple", "ensures result == n + n + n"),
                        new("triple", "ensures result <= 3000")
                    ], OverflowFunction: "triple"),
                new("bounded negation",
                    "fn flip(x: Int) -> Int\n    requires x > -9_223_372_036_854_775_807\n    ensures result + x == 0\n{\n    return -x\n}\n",
                    [
                        new("flip", "ensures result + x == 0")
                    ], OverflowFunction: "flip"),
                new("successive assignments",
                    "fn steps(a: Int) -> Int\n    requires a >= 0 and a <= 100\n    ensures result == 2 * a + 7\n{\n    var total = a\n    total += a\n    total = total + 10\n    total -= 3\n    return total\n}\n",
                    [
                        new("steps", "ensures result == 2 * a + 7")
                    ], OverflowFunction: "steps"),
                new("conditional negation",
                    "fn size(x: Int) -> Int\n    requires x > -1000 and x < 1000\n    ensures result >= 0\n    ensures result == x or result == -x\n{\n    if x < 0 {\n        return -x\n    }\n    return x\n}\n",
                    [
                        new("size", "ensures result >= 0"),
                        new("size", "ensures result == x or result == -x")
                    ]),
                new("500 lets in a chain",
                    "fn chain(x: Int) -> Int requires x >= 0 and x <= 1000 ensures result == x + 499 {\n    let v0 = x\n"
                        + string.Concat(Enumerable.Range(1, 499).Select(static i => $"    let v{i} = v{i - 1} + 1\n"))
                        + "    return v499\n}\n",
                    [
                        new("chain", "ensures result == x + 499")
                    ], OverflowFunction: "chain", Replay: true),
                new("exact formula over a 60-step chain of two inputs",
                    "fn mix(x: Int, y: Int) -> Int requires x >= 0 and x <= 1000 and y >= -50 and y <= 50 ensures result == 31 * x - 30 * y {\n    let v1 = x + x\n"
                        + string.Concat(Enumerable.Range(2, 59).Select(static i => $"    let v{i} = v{i - 1} {(i % 2 == 0 ? "- y" : "+ x")}\n"))
                        + "    return v60\n}\n",
                    [
                        new("mix", "ensures result == 31 * x - 30 * y")
                    ], OverflowFunction: "mix", Replay: true),
                new("wrong formula over a 60-step chain of two inputs",
                    "fn mix(x: Int, y: Int) -> Int requires x >= 0 and x <= 1000 and y >= -50 and y <= 50 ensures result == 31 * x - 29 * y {\n    let v1 = x + x\n"
                        + string.Concat(Enumerable.Range(2, 59).Select(static i => $"    let v{i} = v{i - 1} {(i % 2 == 0 ? "- y" : "+ x")}\n"))
                        + "    return v60\n}\n",
                    [
                        new("mix", "ensures result == 31 * x - 29 * y", string.Empty)
                    ], OverflowFunction: "mix"),
            ],
            cancellationToken);
    }

    private static async Task Signed_quotients_and_remainders_follow_runtime_rules(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckProofCases(
            [
                new("division rounds toward zero",
                    "fn half(n: Int) -> Int\n    ensures result * 2 <= n or n < 0\n    ensures n <= result * 2 + 1 or n < 0\n    ensures result * 2 >= n or n > 0\n    ensures result * 2 - 1 <= n or n > 0\n{\n    return n / 2\n}\n",
                    [
                        new("half", "ensures result * 2 <= n or n < 0"),
                        new("half", "ensures n <= result * 2 + 1 or n < 0"),
                        new("half", "ensures result * 2 >= n or n > 0"),
                        new("half", "ensures result * 2 - 1 <= n or n > 0", "the promise's own arithmetic may overflow or divide by zero")
                    ], OverflowFunction: "half"),
                new("nonpositive dividend and positive variable divisor",
                    "fn credit(total: Int, parts: Int) -> Int\n    requires total <= 0 and parts >= 1\n    ensures result >= total and result <= 0\n{\n    return total / parts\n}\n",
                    [new("credit", "ensures result >= total and result <= 0")], OverflowFunction: "credit"),
                new("remainder follows dividend sign",
                    "fn digit(n: Int) -> Int\n    ensures result > -10 and result < 10\n    ensures result <= 0 or n > 0\n    ensures result >= 0 or n < 0\n{\n    return n % 10\n}\n",
                    [
                        new("digit", "ensures result > -10 and result < 10"),
                        new("digit", "ensures result <= 0 or n > 0"),
                        new("digit", "ensures result >= 0 or n < 0")
                    ]),
                new("overflow inside a promise",
                    "fn big(x: Int) -> Int\n    requires x >= 9_000_000_000_000_000_000\n    ensures result + 9_000_000_000_000_000_000 > 9_223_372_036_854_775_807\n{\n    return x\n}\n",
                    [
                        new("big", "ensures result + 9_000_000_000_000_000_000 > 9_223_372_036_854_775_807", "the promise's own arithmetic may overflow or divide by zero")
                    ]),
            ],
            cancellationToken);
    }

    private static async Task Installments_prove_without_a_quotient_assertion(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            """
            fn installments(total: Int, parts: Int, fee: Int) -> Int
                requires total >= 0 and total <= 1_000_000
                requires parts > 0
                requires fee >= 0 and fee <= 100
            {
                let share = total / parts
                return share + fee
            }
            """,
            cancellationToken);
        AllOverflowsProved(report, "installments");
        ObligationResult addition = report.Results.Single(static result =>
            result.Obligation.Kind == ObligationKind.Overflow && result.Obligation.Operation?.Operation == CoreOperation.AddInt);
        Check.Contains(" divbound ", addition.Certificate!);
        string goal = addition.Obligation.Goal.Text;
        string[] assumptions = [.. addition.Obligation.Assumptions.Select(static assumption => assumption.Text)];
        string certificate = addition.Certificate!;
        Check.True(ProofKernel.Check(goal, assumptions, certificate).IsAccepted, "the primary kernel accepts the quotient proof");
        Check.True(SecondChecker.Check(goal, assumptions, certificate, SecondChecker.DefaultStepBudget).Accepted,
            "the second kernel accepts the quotient proof");
    }

    private static async Task The_same_question_is_searched_once_and_charged_each_time(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Term[] items = [.. Enumerable.Range(0, 4).Select(static i => Term.Name("x" + i.ToString(CultureInfo.InvariantCulture)))];
        Formula goal = Formula.Below(Term.Apply("f", [items[0]]), Term.Apply("f", [items[1]]));
        Formula[] assumptions =
        [
            .. items.Zip(items.Skip(1), static (a, b) => Formula.AtMost(Term.Apply("f", [a]), Term.Apply("f", [b]))),
            .. Enumerable.Range(0, 5).Select(static i => Formula.Or(Formula.Name("p" + i.ToString(CultureInfo.InvariantCulture)), Formula.Name("q" + i.ToString(CultureInfo.InvariantCulture)))),
        ];
        ProofAttempt attempt = AutoProver.Prove(goal, assumptions, AutoProver.DefaultStepBudget, AutoProver.DefaultWorkBudget, cancellationToken);
        Check.True(!attempt.Found, "nothing makes f(x0) smaller than f(x1)");
        Check.Equal(688L, attempt.Work, "the charged work");
        Check.Equal(12, attempt.Searches, "searches really done");
    }

    private static async Task A_quotient_probe_never_uses_up_the_proof_budget(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Formula quotientAtMostZero = Formula.AtMost(Term.Divide(Term.Name("a"), Term.Name("d")), Term.Number(0));
        Formula goal = Formula.Or(Formula.Name("q"), quotientAtMostZero);
        Formula[] assumptions = [Formula.Or(Formula.Name("p"), Formula.Name("q")), Formula.Not(Formula.Name("p"))];
        ProofAttempt attempt = AutoProver.Prove(goal, assumptions, 100, 15, cancellationToken);
        Check.True(attempt.Found, "the proof by or-elim fits in 15 work units even though d is unconstrained: " + attempt.Reason);
        Check.True(ProofKernel.Check(goal.Text, [.. assumptions.Select(static a => a.Text)], attempt.Certificate!).IsAccepted, "the kernel accepts it");
    }

    private static async Task True_and_false_values_are_proved_by_search(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn both(a: Bool, b: Bool) -> Bool\n    ensures result == (a and b)\n    ensures not result or a\n{\n    if a {\n        return b\n    }\n    return false\n}\n\n"
            + "fn either(a: Bool, b: Bool) -> Bool\n    ensures result == (b or a)\n{\n    return a or b\n}\n",
            cancellationToken);
        IsProved(report, "both", "ensures result == (a and b)");
        IsProved(report, "both", "ensures not result or a");
        IsProved(report, "either", "ensures result == (b or a)");
    }
}
