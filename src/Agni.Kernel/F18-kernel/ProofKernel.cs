namespace Agni.Kernel;

public enum KernelVerdict
{
    Accepted,
    Refused,
}

public sealed record KernelResult(KernelVerdict Verdict, int Step, string Reason)
{
    public bool IsAccepted => Verdict == KernelVerdict.Accepted;
}

public static class ProofKernel
{
    public const string Header = "agni-certificate 1";

    public const int DefaultStepBudget = 100_000;

    public const int MaxStepBudget = 10_000_000;

    public const int MaxCertificateChars = 8_000_000;

    public const int MaxLineChars = 1_000_000;

    public const int MaxDepth = 1_000;

    public const int MaxDigits = 1_000;

    public const int MaxNameLength = 200;

    public const int MaxBits = 13_000;

    public const long LinWorkLimit = 200_000;

    public const long MulboundWork = 4;

    public const int MaxDegree = 16;

    public const int MaxMonomials = 2_000;

    public const long PolyWorkLimit = 10_000_000;

    public const int MaxCases = 65_536;

    public static KernelResult Check(string goal, IReadOnlyList<string> assumptions, string certificate) =>
        Check(goal, assumptions, certificate, DefaultStepBudget);

    public static KernelResult Check(string goal, IReadOnlyList<string> assumptions, string certificate, int stepBudget)
    {
        ArgumentNullException.ThrowIfNull(goal);
        ArgumentNullException.ThrowIfNull(assumptions);
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentOutOfRangeException.ThrowIfLessThan(stepBudget, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(stepBudget, MaxStepBudget);
        foreach (string assumption in assumptions)
        {
            ArgumentNullException.ThrowIfNull(assumption, nameof(assumptions));
        }

        return new Checker(stepBudget).Run(goal, assumptions, certificate);
    }
}

internal sealed class Refusal : Exception
{
    public Refusal()
    {
    }

    public Refusal(string message)
        : base(message)
    {
    }

    public Refusal(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public static void Unless(bool condition, string reason)
    {
        if (!condition)
        {
            throw new Refusal(reason);
        }
    }
}
