using Agni.Kernel;
using Agni.TestRunner;

namespace Agni.Tests.Kernel;

internal static class KernelReaderTests
{
    [Test(Smoke = true)]
    private static Task Header_must_name_version_1(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "reader-wrong-header", "reader-no-steps");

    [Test]
    private static Task Lines_must_be_well_formed(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(
            cancellationToken,
            "reader-empty-line",
            "reader-unknown-rule",
            "reader-unbalanced",
            "reader-trailing-words",
            "reader-keyword-as-name");

    [Test]
    private static Task Last_step_must_conclude_false(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "reader-last-step-not-false", "reader-no-final-newline-accept");

    [Test(Smoke = true)]
    private static Task Step_budget(CancellationToken cancellationToken) =>
        CertificateCases.ExpectAsync(cancellationToken, "budget-refuse", "budget-accept");

    [Test]
    private static async Task Budget_outside_its_range_is_a_caller_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string certificate = KernelTrapTests.Certificate("1 hyp 1 : p", "2 goal : (not p)", "3 contra #1 #2 : false");
        foreach (int budget in new[] { 0, -1, ProofKernel.MaxStepBudget + 1 })
        {
            try
            {
                ProofKernel.Check("p", ["p"], certificate, budget);
                Check.Fail($"a budget of {budget} should be refused as a caller error");
            }
            catch (ArgumentOutOfRangeException)
            {
            }
        }
    }

    [Test]
    private static async Task Unreadable_goal_or_assumption_is_refused_before_step_1(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string certificate = KernelTrapTests.Certificate("1 hyp 1 : p", "2 goal : (not p)", "3 contra #1 #2 : false");
        KernelResult goal = ProofKernel.Check("(not p", ["p"], certificate);
        Check.True(!goal.IsAccepted && goal.Step == 0, goal.Reason);
        Check.Contains("the goal cannot be read", goal.Reason);
        KernelResult assumption = ProofKernel.Check("p", ["p", "p q"], certificate);
        Check.True(!assumption.IsAccepted && assumption.Step == 0, assumption.Reason);
        Check.Contains("assumption 2 cannot be read", assumption.Reason);
    }

    [Test]
    private static async Task Over_long_line_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string padded = "1 hyp 1 : p" + new string(' ', ProofKernel.MaxLineChars);
        KernelResult result = ProofKernel.Check("p", ["p"], KernelTrapTests.Certificate(padded, "2 goal : (not p)", "3 contra #1 #2 : false"));
        Check.True(!result.IsAccepted && result.Step == 1, result.Reason);
    }

    [Test]
    private static async Task Deeply_nested_assume_scopes_are_checked(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const int Depth = 20_000;
        var steps = new List<string> { "1 hyp 1 : p" };
        for (int i = 0; i < Depth; i++)
        {
            steps.Add($"{steps.Count + 1} assume : (not p)");
        }

        steps.Add($"{steps.Count + 1} contra #1 #{steps.Count} : false");
        for (int scope = Depth + 1; scope >= 2; scope--)
        {
            steps.Add($"{steps.Count + 1} close #{scope} #{steps.Count} : (not (not p))");
            if (scope > 2)
            {
                steps.Add($"{steps.Count + 1} contra #{scope - 1} #{steps.Count} : false");
            }
        }

        steps.Add($"{steps.Count + 1} goal : (not p)");
        steps.Add($"{steps.Count + 1} contra #{steps.Count} #{steps.Count - 1} : false");
        KernelResult result = ProofKernel.Check("p", ["p"], KernelTrapTests.Certificate([.. steps]));
        Check.True(result.IsAccepted, $"{Depth} nested assume scopes: {result.Reason} at step {result.Step}");

        steps[^1] = $"{steps.Count} contra #{Depth + 1} #{steps.Count - 1} : false";
        KernelResult closed = ProofKernel.Check("p", ["p"], KernelTrapTests.Certificate([.. steps]));
        Check.True(!closed.IsAccepted && closed.Step == steps.Count, "a step from a closed scope deep down cannot be cited: " + closed.Reason);
    }

    [Test]
    private static async Task Citing_a_large_step_many_times_stays_fast(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string big = "(+ x0 0)";
        for (int i = 1; i < 900; i++)
        {
            big = $"(+ {big} x{i})";
        }

        string fact = $"(<= {big} 0)";
        var steps = new List<string> { $"1 hyp 1 : {fact}", $"2 goal : (not {fact})" };
        for (int i = 0; i < 20_000; i++)
        {
            steps.Add(i % 400 != 0 ? $"{steps.Count + 1} contra #1 #2 : false" : $"{steps.Count + 1} lin #1 1 #2 1 #1 1 #2 1 : false");
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        KernelResult result = ProofKernel.Check(fact, [fact], KernelTrapTests.Certificate([.. steps]));
        Check.True(result.IsAccepted, result.Reason);
        Check.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"20000 citations of a large step took {watch.Elapsed}");
    }

    [Test]
    private static async Task Same_input_always_gives_the_same_answer(CancellationToken cancellationToken)
    {
        IReadOnlyList<CertificateCase> all = await CertificateCases.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        foreach (CertificateCase test in all)
        {
            KernelResult first = CertificateCases.Run(test);
            KernelResult second = CertificateCases.Run(test);
            Check.Equal(first, second, test.Name + " (the kernel keeps no state between calls)");
        }
    }
}
