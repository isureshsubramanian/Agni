using Agni.Kernel;
using Agni.Prover;
using Agni.TestRunner;

namespace Agni.Tests.BitsNonLinear;

internal static class Review24FoundTests
{
    private static readonly string[] OddCubesPositive = ["(<= 0 x)", "(<= 0 y)", "(= (+ (* x (* x x)) (* y (* y y))) 0)", "(< 0 x)"];

    private static readonly string[] OddCubesFacts = ["(<= 0 x)", "(<= 0 y)", "(= (+ (* x (* x x)) (* y (* y y))) 0)"];

    [Test(FullGate = true)]
    private static async Task Review24_a_certificate_whose_square_bases_pass_the_kernel_size_limit_is_too_large_not_kernel_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Formula[] facts = [.. OddCubesPositive.Select(PositivstellensatzTests.Read)];
        AlgebraRefutation result = AlgebraCertificates.Refute(facts, AlgebraLimits.Default, cancellationToken);
        Check.True(!result.Reason.StartsWith(AlgebraCertificates.KernelRefused, StringComparison.Ordinal), "the solver checks every number it writes against the kernel's limits before the kernel sees it: " + result.Reason[..Math.Min(200, result.Reason.Length)]);
        AlgebraAttempt attempt = AlgebraProver.Prove(PositivstellensatzTests.Read("(= x 0)"), [.. OddCubesFacts.Select(PositivstellensatzTests.Read)], AlgebraLimits.Default, cancellationToken);
        Check.True(!attempt.Reason.StartsWith(AlgebraCertificates.KernelRefused, StringComparison.Ordinal), "x >= 0, y >= 0, x^3 + y^3 == 0 gives x == 0 without a kernel refusal: " + attempt.Reason[..Math.Min(200, attempt.Reason.Length)]);
        Check.True(!string.Equals(SolverReason.Fixed(attempt.Reason), SolverReason.KernelRefused, StringComparison.Ordinal), "the verify reason code is not solver-kernel-refused");
    }

    [Test(FullGate = true)]
    private static async Task Review24_a_goal_above_the_solver_degree_limit_says_too_large_not_no_proof(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Formula goal = PositivstellensatzTests.Read("(<= 0 (+ (- (* x (* x (* x (* x (* x (* x (* x (* x (* x x))))))))) (* 4 (* x (* x (* x (* x x)))))) 4))");
        AlgebraAttempt attempt = AlgebraProver.Prove(goal, [], AlgebraLimits.Default, cancellationToken);
        Check.True(!attempt.Found, "degree 10 is above the default limit of 8 (D-425)");
        Check.Equal(SolverReason.TooLarge, SolverReason.Fixed(attempt.Reason), "a degree-10 goal is never searched, so the reason is the size limit: " + attempt.Reason);
    }
}
