using Agni.Kernel;
using Agni.TestRunner;

namespace Agni.Tests.Kernel;

internal static class KernelTrapTests
{
    [Test(Smoke = true)]
    private static Task Variable_capture_when_filling_in_a_for_all(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "trap-capture", "alpha-refuse", "alpha-accept");

    [Test]
    private static Task A_new_name_already_in_use(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "trap-not-fresh", "trap-not-fresh-bound-name");

    [Test]
    private static Task Rewriting_under_a_binder_of_the_same_name(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "trap-subst-under-binder");

    [Test(Smoke = true)]
    private static Task A_step_citing_itself_or_a_later_step(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "trap-cites-itself", "trap-cites-later");

    [Test]
    private static Task Two_steps_with_one_number(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "trap-two-steps-one-number", "trap-step-skipped");

    [Test(Smoke = true)]
    private static Task A_sneaked_in_extra_assumption(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(
            cancellationToken,
            "trap-extra-assumption-number",
            "trap-extra-assumption-open-scope",
            "trap-closed-scope-cited");

    [Test]
    private static Task A_proof_of_a_different_goal(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "trap-different-goal", "goal-refuse");

    [Test]
    private static Task Number_overflow(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "trap-overflow");

    [Test]
    private static Task Rounding_of_negative_numbers(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(
            cancellationToken,
            "trap-rounding-negative-accept",
            "trap-rounding-negative",
            "trap-rounding-positive");

    [Test]
    private static async Task Floor_division_rounds_toward_minus_infinity(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (int Numerator, int Divisor, int Floor)[] cases = [(7, 2, 3), (-7, 2, -4), (-6, 2, -3), (0, 5, 0), (-1, 3, -1), (1, 3, 0)];
        foreach ((int numerator, int divisor, int floor) in cases)
        {
            string goal = $"(<= x {floor})";
            string certificate = Certificate(
                $"1 hyp 1 : (<= (* {divisor} x) {numerator})",
                $"2 lin #1 1 : {goal}",
                $"3 goal : (not {goal})",
                "4 contra #2 #3 : false");
            KernelResult result = ProofKernel.Check(goal, [$"(<= (* {divisor} x) {numerator})"], certificate);
            Check.True(result.IsAccepted, $"{divisor}x <= {numerator} gives x <= {floor}: {result.Reason}");

            string tooStrong = $"(<= x {floor - 1})";
            KernelResult refused = ProofKernel.Check(
                tooStrong,
                [$"(<= (* {divisor} x) {numerator})"],
                Certificate(
                    $"1 hyp 1 : (<= (* {divisor} x) {numerator})",
                    $"2 lin #1 1 : {tooStrong}",
                    $"3 goal : (not {tooStrong})",
                    "4 contra #2 #3 : false"));
            Check.Equal(2, refused.Step, $"x <= {floor - 1} does not follow from {divisor}x <= {numerator}");
        }
    }

    [Test(Smoke = true)]
    private static Task Look_alike_unicode_names(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "trap-lookalike-name", "trap-lookalike-digit");

    [Test]
    private static async Task Look_alike_names_in_the_goal_or_assumptions(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string certificate = Certificate("1 hyp 1 : p", "2 goal : (not p)", "3 contra #1 #2 : false");
        Check.True(ProofKernel.Check("p", ["p"], certificate).IsAccepted, "the plain ASCII case is accepted");
        KernelResult goal = ProofKernel.Check("\u0440", ["p"], certificate);
        Check.True(!goal.IsAccepted && goal.Step == 0, "a Cyrillic letter in the goal is refused before step 1: " + goal.Reason);
        KernelResult assumption = ProofKernel.Check("p", ["p\u200B"], certificate);
        Check.True(!assumption.IsAccepted && assumption.Step == 0, "an invisible character in an assumption is refused: " + assumption.Reason);
    }

    [Test]
    private static async Task Text_that_reads_two_ways(CancellationToken cancellationToken)
    {
        await CertificateCases.ExpectAsync(
            cancellationToken,
            "trap-two-readings-leading-zero",
            "trap-two-readings-arity",
            "trap-two-readings-role",
            "trap-two-readings-minus").ConfigureAwait(false);
        string[] unreadable = ["(<= x -0)", "(<= x +1)", "(<= x 1.0)", "(<= x 1e3)", "(<= x 0x1)", "(< x\ty)"];
        foreach (string goal in unreadable)
        {
            KernelResult result = ProofKernel.Check(goal, [], Certificate("1 goal : (not (<= x 0))"));
            Check.True(!result.IsAccepted && result.Step == 0, $"'{goal}' must be refused as unreadable: {result.Reason}");
        }

        KernelResult windows = ProofKernel.Check("p", ["p"], "agni-certificate 1\r\n1 hyp 1 : p\r\n2 goal : (not p)\r\n3 contra #1 #2 : false\r\n");
        Check.True(!windows.IsAccepted && windows.Step == 0, "Windows line ends are refused: " + windows.Reason);
    }

    [Test]
    private static async Task Very_deep_nesting(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.True(Nested(ProofKernel.MaxDepth - 2).IsAccepted, "nesting just inside the limit is accepted");
        KernelResult deep = Nested(ProofKernel.MaxDepth + 1);
        Check.True(!deep.IsAccepted, "nesting beyond the limit is refused");
        Check.Contains("nested at most", deep.Reason);
        KernelResult huge = Nested(200_000);
        Check.True(!huge.IsAccepted && huge.Step == 0, "very deep nesting is refused without running out of stack");
    }

    [Test]
    private static async Task Huge_numbers(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string most = "9" + new string('0', ProofKernel.MaxDigits - 1);
        string tooMany = most + "0";
        Check.True(Bound(most).IsAccepted, "a number with the most digits allowed is accepted");
        KernelResult refused = Bound(tooMany);
        Check.True(!refused.IsAccepted && refused.Step == 0, "a number with too many digits is refused: " + refused.Reason);

        string product = "x";
        for (int i = 0; i < 6; i++)
        {
            product = $"(* {most} {product})";
        }

        string goal = $"(<= {product} 0)";
        KernelResult grown = ProofKernel.Check(goal, [goal], Certificate($"1 hyp 1 : {goal}", "2 goal : (not " + goal + ")", "3 lin #1 1 #2 1 : false"));
        Check.True(!grown.IsAccepted && grown.Step == 3, "a product that grows past the size limit is refused: " + grown.Reason);
        Check.Contains("grew beyond", grown.Reason);
    }

    private static KernelResult Bound(string number)
    {
        string goal = $"(<= x {number})";
        return ProofKernel.Check(goal, [goal], Certificate($"1 hyp 1 : {goal}", $"2 goal : (not {goal})", "3 contra #1 #2 : false"));
    }

    private static KernelResult Nested(int depth)
    {
        string formula = string.Concat(Enumerable.Repeat("(not ", depth)) + "p" + new string(')', depth);
        return ProofKernel.Check(formula, [formula], Certificate($"1 hyp 1 : {formula}", $"2 goal : (not {formula})", "3 contra #1 #2 : false"));
    }

    internal static string Certificate(params string[] steps) =>
        ProofKernel.Header + "\n" + string.Concat(steps.Select(static s => s + "\n"));
}
