using System.Globalization;
using Agni.Algebra;
using Agni.Kernel;

namespace Agni.Prover;

public sealed record SolverBudget
{
    public static SolverBudget Default { get; } = new();

    public int MaxDegree { get; init; } = 6;

    public int MaxUnknowns { get; init; } = 6;

    public int GroebnerMaxBasis { get; init; } = 200;

    public int GroebnerMaxDegree { get; init; } = 12;

    public int GroebnerWorkUnits { get; init; } = 50_000;

    public int SdpMaxIterations { get; init; } = 120;

    public int SdpMaxSide { get; init; } = 120;

    public int SdpRoundingChecks { get; init; } = 240;

    public long SdpMaxWork { get; init; } = 20_000_000_000;

    public int LpMaxPivots { get; init; } = 20_000;

    public int LpMaxColumns { get; init; } = 2_000;

    public int MaxProducts { get; init; } = 2_000;

    public int ReductionWork { get; init; } = 50_000;

    public int LargeNumberBits { get; init; } = 62;

    public long FileWork { get; init; } = 50_000_000;

    public AlgebraLimits Limits(int kernelMaxBits, int kernelMaxDigits, int kernelMaxDegree, int kernelMaxMonomials) => new()
    {
        MaxDegree = MaxDegree,
        MaxUnknowns = MaxUnknowns,
        MaxProducts = MaxProducts,
        ReductionWork = ReductionWork,
        LargeNumberBits = LargeNumberBits,
        KernelMaxBits = kernelMaxBits,
        KernelMaxDigits = kernelMaxDigits,
        KernelMaxDegree = kernelMaxDegree,
        KernelMaxMonomials = kernelMaxMonomials,
        Groebner = new GroebnerLimits(GroebnerMaxBasis, GroebnerMaxDegree, GroebnerWorkUnits)
        {
            MaxBits = kernelMaxBits,
            MaxCofactorDegree = kernelMaxDegree,
            MaxCofactorTerms = kernelMaxMonomials,
        },
        Simplex = new SimplexLimits(LpMaxColumns, LpMaxPivots),
        Sdp = new SdpLimits(SdpMaxIterations, SdpMaxSide, SdpRoundingChecks, SdpMaxWork),
    };

    public AlgebraLimits KernelLimits() => Limits(ProofKernel.MaxBits, ProofKernel.MaxDigits, ProofKernel.MaxDegree, ProofKernel.MaxMonomials);
}

public sealed class SolverAccount(SolverBudget budget)
{
    private readonly AlgebraLimits limits = budget.KernelLimits();

    public SolverBudget Budget { get; } = budget;

    public AlgebraLimits AlgebraLimits => limits;

    public long Used { get; private set; }

    public Action? Starting { get; set; }

    public bool IntegerCuts { get; init; }

    public bool Spent => Used >= Budget.FileWork;

    public void Charge(long units) => Used += Math.Max(0, units);
}

public static class SolverReason
{
    public const string OutOfSteps = "the algebra solver ran out of steps";

    public const string NoProof = "no sum-of-squares proof found; a lemma may help";

    public const string TooLarge = "the problem is too large for the algebra solver; a lemma may help";

    public const string CertificateTooLarge = "the algebra solver's proof is too large for the kernel";

    public const string Precision = "the algebra solver's numeric search lost precision";

    public const string KernelRefused = "the kernel refused the algebra solver's proof";

    public const string Fault = "the algebra solver's answer did not add up (solver fault)";

    public const string FileBudgetUsed = "the algebra solver's budget for this file was used up before this was tried";

    public const string UnknownsStart = "too many unknowns for the algebra solver: ";

    public static string TooManyUnknowns(int unknowns, int most) =>
        UnknownsStart + unknowns.ToString(CultureInfo.InvariantCulture) + " (most " + most.ToString(CultureInfo.InvariantCulture) + ")";

    private static readonly (string Code, string Text)[] Codes =
    [
        ("solver-out-of-steps", OutOfSteps),
        ("solver-no-proof", NoProof),
        ("solver-too-large", TooLarge),
        ("solver-proof-too-large", CertificateTooLarge),
        ("solver-precision", Precision),
        ("solver-kernel-refused", KernelRefused),
        ("solver-fault", Fault),
        ("solver-file-budget", FileBudgetUsed),
        ("solver-too-many-unknowns", UnknownsStart),
    ];

    public static IReadOnlyList<(string Code, string Text)> All => Codes;

    public static string? CodeIn(string? reason)
    {
        if (reason is null)
        {
            return null;
        }

        foreach ((string code, string text) in Codes)
        {
            if (reason.Contains(text, StringComparison.Ordinal))
            {
                return code;
            }
        }

        return null;
    }

    public static string Fixed(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (raw.StartsWith(UnknownsStart, StringComparison.Ordinal) || Codes.Any(c => string.Equals(c.Text, raw, StringComparison.Ordinal)))
        {
            return raw;
        }

        if (raw.StartsWith(OutOfSteps, StringComparison.Ordinal) || raw.Contains("used up its work budget", StringComparison.Ordinal))
        {
            return OutOfSteps;
        }

        if (raw.StartsWith(AlgebraCertificates.KernelRefused, StringComparison.Ordinal))
        {
            return KernelRefused;
        }

        if (string.Equals(raw, AlgebraCertificates.TooLargeForKernel, StringComparison.Ordinal)
            || raw.Contains("past the kernel's", StringComparison.Ordinal))
        {
            return CertificateTooLarge;
        }

        if (raw.StartsWith("too many ", StringComparison.Ordinal) || raw.Contains("reached its", StringComparison.Ordinal))
        {
            return TooLarge;
        }

        if (raw.Contains("solver fault", StringComparison.Ordinal) || raw.Contains("did not re-check", StringComparison.Ordinal))
        {
            return Fault;
        }

        return raw.Contains("lost precision", StringComparison.Ordinal) ? Precision : NoProof;
    }
}
