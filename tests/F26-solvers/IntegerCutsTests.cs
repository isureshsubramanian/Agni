using Agni.Algebra;
using Agni.Core;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Prover;
using Agni.Tests.Functions;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.IntegerSolvers;

internal static class IntegerCutsTests
{
    private const string Pugh = "27 <= 11*x + 13*y and 11*x + 13*y <= 45 and -10 <= 7*x - 9*y and 7*x - 9*y <= 4";

    [Test]
    private static async Task Verify_distinguishes_empty_and_feasible_integer_systems(CancellationToken cancellationToken)
    {
        (string Name, string Parameters, string Requires, string Verdict)[] rows =
        [
            ("pugh", "x: Int, y: Int", Pugh, "Proved"),
            ("parity", "x: Int, y: Int, z: Int", "2*x + 4*y + 6*z == 7", "Proved"),
            ("strip", "x: Int, y: Int", "3*x - 3*y >= 1 and 3*x - 3*y <= 2 and x >= 0 and y >= 0", "Proved"),
            ("between", "x: Int, y: Int", "2*y >= x and 2*y <= x + 1 and x >= 0 and x <= 10 and 2*x - 4*y == 1", "Proved"),
            ("determinant_three", "x: Int, y: Int", "2*x + y == 1 and x + 2*y == 1", "Proved"),
            ("feasible_lemma", "x: Int, y: Int", "27 <= 11*x + 13*y and 11*x + 13*y <= 45 and -11 <= 7*x - 9*y and 7*x - 9*y <= 4", "not sure"),
            ("feasible_function", "x: Int, y: Int", "27 <= 11*x + 13*y and 11*x + 13*y <= 45 and -11 <= 7*x - 9*y and 7*x - 9*y <= 4", "Broken"),
        ];

        using CliKit kit = CliKit.Open("f26-integer-cuts");
        foreach ((string name, string parameters, string requires, string expected) in rows)
        {
            string header = expected == "Broken" ? $"fn {name}({parameters}) -> Int" : $"lemma {name}({parameters})";
            string promise = expected == "Broken" ? "result == 12345" : "x == 12345";
            string body = expected == "Broken" ? "{ return x }" : "{ }";
            await kit.WriteAsync("system.agni", $"{header}\n    requires {requires}\n    ensures {promise}\n{body}\n", cancellationToken).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "system.agni").ConfigureAwait(false);
            Check.Equal(expected == "Broken" ? 1 : 0, result.ExitCode, $"{name}: {result.Error}\n{result.Output}");
            string verdict = result.Output.Split('\n').Single(line => line.Contains($"  {name}  ensures ", StringComparison.Ordinal));
            Check.Equal(expected, verdict[..verdict.IndexOf($"  {name}", StringComparison.Ordinal)].Trim(), result.Output);
        }
    }

    [Test]
    private static async Task Exact_search_shares_its_budget_across_relaxations(CancellationToken cancellationToken)
    {
        await Task.Yield();
        LinearConstraint[] rows =
        [
            new([Rational.One], Relation.AtLeast, Rational.Parse("-3/4")),
            new([Rational.One], Relation.AtMost, Rational.Parse("-1/4")),
        ];
        IntegerSearchResult closed = BranchAndBound.Refute(1, rows, SimplexLimits.Default, 100_000, 10, cancellationToken);
        Check.Equal(LpStatus.Infeasible, closed.Status, "the fractional interval has no integer point");
        Check.True(closed.Tree is IntegerSplit { Lower: IntegerLeaf, Upper: IntegerLeaf } split && split.Floor == -1, "the negative fractional point splits at floor -1");
        IntegerSearchResult stopped = BranchAndBound.Refute(1, rows, SimplexLimits.Default, closed.Work - 1, 10, cancellationToken);
        Check.Equal(LpStatus.OutOfSteps, stopped.Status, "the last relaxation cannot exceed the shared work budget");
        Check.True(stopped.Tree is null && stopped.Work < closed.Work, "an incomplete tree has no proof");

        CoreProgram program = CoreKit.Lower($"lemma pugh(x: Int, y: Int)\n    requires {Pugh}\n    ensures x == 12345\n{{ }}\n");
        VerificationReport baseline = await Counterexamples.VerifyAsync(program, runMain: true, new ReplayRuns(), null, null, cancellationToken).ConfigureAwait(false);
        Check.True(!baseline.Promises.Single(static p => p.Promise.Text.StartsWith("ensures", StringComparison.Ordinal)).Proved,
            "the baseline prover has no integer search");
        VerificationReport exhausted = await Counterexamples.VerifyAsync(
            program, runMain: true, new ReplayRuns(), null, SolverBudget.Default with { LpMaxPivots = 0 }, cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = exhausted.Promises.Single(static p => p.Promise.Text.StartsWith("ensures", StringComparison.Ordinal));
        Check.True(!verdict.Proved, "an exhausted solver cannot prove Pugh");
        Check.Contains(SolverReason.OutOfSteps, verdict.Reason);
        Check.Equal("solver-out-of-steps", SolverReason.CodeIn(verdict.Reason), "the existing reason code");
    }
}
