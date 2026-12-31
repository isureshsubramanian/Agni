using Agni.Core;
using Agni.Kernel;
using Agni.Obligations;
using Agni.Prover;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class KernelGateTests
{
    private const string Fee =
        "fn add_fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000_000\n    ensures result > amount\n{\n    return amount + 25\n}\n";

    [Test(Smoke = true)]
    private static Task Kernel_certificate_acceptance(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("refused certificate", A_certificate_the_kernel_refuses_never_counts_as_proved),
                ("both checkers must accept", A_proof_the_second_checker_refuses_never_counts_as_proved),
                ("wrong goal", A_certificate_for_one_goal_does_not_prove_another),
                ("reserved names", Certificates_use_only_plain_ascii_names_even_for_agni_names_the_kernel_reserves),
                ("source obligation locations", Each_obligation_comes_from_the_core_form_with_its_place),
            ],
            cancellationToken);

    private static async Task A_certificate_the_kernel_refuses_never_counts_as_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Fee, cancellationToken);
        ObligationResult proved = report.Results.First(static r => r.Proved && r.Obligation.Kind == ObligationKind.Ensures);
        string[] lines = proved.Certificate!.TrimEnd('\n').Split('\n');
        string tampered = string.Join('\n', lines.Select((line, i) => i == 1 ? line.Replace("25", "24", StringComparison.Ordinal) : line)) + "\n";
        string skipped = string.Join('\n', lines.Where((_, i) => i != 2)) + "\n";
        foreach (string bad in new[] { tampered, skipped, ProofKernel.Header + "\n1 true : true\n" })
        {
            ObligationResult judged = Verifier.Judge(proved.Obligation, bad, ProofKernel.DefaultStepBudget);
            Check.True(!judged.Proved, "a refused certificate is not Proved:\n" + bad);
            Check.Contains("the kernel refused the prover's certificate at step", judged.Reason);
        }

        Check.True(Verifier.Judge(proved.Obligation, proved.Certificate!, ProofKernel.DefaultStepBudget).Proved, "the real certificate is accepted");
    }

    private static async Task A_proof_the_second_checker_refuses_never_counts_as_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Fee, cancellationToken);
        ObligationResult proved = report.Results.First(static r => r.Proved && r.Obligation.Kind == ObligationKind.Ensures);
        string? seen = null;
        ObligationResult judged = Verifier.Judge(proved.Obligation, proved.Certificate!, ProofKernel.DefaultStepBudget,
            (goal, _, certificate, _) =>
            {
                seen = goal + certificate;
                return new Agni.Kernel.Second.SecondResult(false, 3, "planted refusal");
            });
        Check.Equal(proved.Obligation.Goal.Text + proved.Certificate, seen, "the second checker gets the same goal and proof");
        Check.True(!judged.Proved, "one checker is not enough");
        Check.Contains(Verifier.CheckersDisagree, judged.Reason);
        Check.Contains("step 3: planted refusal", judged.Reason);
    }

    private static async Task A_certificate_for_one_goal_does_not_prove_another(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Fee, cancellationToken);
        ObligationResult proved = report.Results.First(static r => r.Proved && r.Obligation.Kind == ObligationKind.Ensures);
        Obligation other = proved.Obligation with { Goal = Formula.Below(Term.Number(5), Term.Number(1)) };
        Check.True(!Verifier.Judge(other, proved.Certificate!, ProofKernel.DefaultStepBudget).Proved, "a different goal is refused");
        Obligation fewer = proved.Obligation with { Assumptions = [.. proved.Obligation.Assumptions.Take(1)] };
        Check.True(!Verifier.Judge(fewer, proved.Certificate!, ProofKernel.DefaultStepBudget).Proved, "fewer assumptions are refused");
    }

    private static async Task Certificates_use_only_plain_ascii_names_even_for_agni_names_the_kernel_reserves(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn lin(goal: Int, close: Int, hyp: Int) -> Int\n    requires goal >= 0 and goal <= 10\n    requires close >= 0 and close <= 10\n    requires hyp >= 0 and hyp <= 10\n    ensures result == goal + close + hyp - hyp\n{\n    return goal + close\n}\n",
            cancellationToken);
        IsProved(report, "lin", "ensures result == goal + close + hyp - hyp");
        foreach (ObligationResult result in report.Results.Where(static r => r.Proved))
        {
            Check.True(result.Certificate!.All(static c => c == '\n' || (c >= ' ' && c <= '~')), "printable ASCII only");
            Check.DoesNotContain(" goal ", result.Obligation.Goal.Text + " ");
        }

        EveryProofPassesTheKernel(report);
    }

    private static async Task Each_obligation_comes_from_the_core_form_with_its_place(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower(Fee + "\nfn main() {\n    print(\"{add_fee(3)}\")\n}\n", "f19.agni");
        ObligationSet set = ObligationGenerator.Generate(program);
        Check.SameItems(
            [ObligationKind.Overflow, ObligationKind.Ensures, ObligationKind.Requires],
            set.Obligations.Select(static o => o.Kind),
            "one overflow, one ensures, one requires");
        Obligation requires = set.Obligations.Single(static o => o.Kind == ObligationKind.Requires);
        Check.Equal("main", requires.Function, "the requires obligation sits in the caller");
        Check.Equal("add_fee$requires$1", requires.Helper, "the requires obligation names its promise");
        Obligation ensures = set.Obligations.Single(static o => o.Kind == ObligationKind.Ensures);
        Check.Contains("(<= 0 amount_1)", string.Join(" ", ensures.Assumptions.Select(static a => a.Text)));
    }
}
