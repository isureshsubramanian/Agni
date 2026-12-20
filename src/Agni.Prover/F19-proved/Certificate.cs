using System.Globalization;
using System.Text;
using Agni.Kernel;
using Agni.Kernel.Second;

namespace Agni.Prover;

internal sealed class OutOfBudget : Exception
{
    public OutOfBudget()
    {
    }

    public OutOfBudget(string message)
        : base(message)
    {
    }

    public OutOfBudget(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

internal sealed class CertificateWriter
{
    public const string Header = "agni-certificate 1";

    private readonly List<string> lines = [Header];

    private readonly int stepBudget;

    private readonly long workBudget;

    private long work;

    public CertificateWriter(int stepBudget, long workBudget, CancellationToken cancellationToken = default)
    {
        this.stepBudget = stepBudget;
        this.workBudget = workBudget;
        CancellationToken = cancellationToken;
    }

    public CancellationToken CancellationToken { get; }

    public CertificateWriter Fork(long allowance)
    {
        var fork = new CertificateWriter(stepBudget, work + allowance, CancellationToken) { work = work };
        fork.lines.Clear();
        fork.lines.AddRange(lines);
        return fork;
    }

    public void Adopt(CertificateWriter fork)
    {
        ArgumentNullException.ThrowIfNull(fork);
        lines.Clear();
        lines.AddRange(fork.lines);
        work = fork.work;
    }

    public int Steps => lines.Count - 1;

    public long Work => work;

    public long Remaining => workBudget - work;

    public int Add(string rule, string arguments, Formula result)
    {
        int step = lines.Count;
        if (step > stepBudget)
        {
            throw new OutOfBudget("the proof needs more than " + stepBudget.ToString(CultureInfo.InvariantCulture) + " steps");
        }

        string text = arguments.Length == 0
            ? step.ToString(CultureInfo.InvariantCulture) + " " + rule + " : " + result.Text
            : step.ToString(CultureInfo.InvariantCulture) + " " + rule + " " + arguments + " : " + result.Text;
        lines.Add(text);
        Spend(1);
        return step;
    }

    public int Conclude(int step)
    {
        if (step == Steps)
        {
            return step;
        }

        string line = lines[step];
        int space = line.IndexOf(' ', StringComparison.Ordinal);
        string rest = line[(space + 1)..];
        if (rest.StartsWith("assume ", StringComparison.Ordinal) || rest.StartsWith("close ", StringComparison.Ordinal))
        {
            return step;
        }

        int next = lines.Count;
        if (next > stepBudget)
        {
            throw new OutOfBudget("the proof needs more than " + stepBudget.ToString(CultureInfo.InvariantCulture) + " steps");
        }

        lines.Add(next.ToString(CultureInfo.InvariantCulture) + " " + rest);
        Spend(1);
        return next;
    }

    public void Truncate(int steps)
    {
        if (steps < lines.Count - 1)
        {
            lines.RemoveRange(steps + 1, lines.Count - 1 - steps);
        }
    }

    public void Spend(long units)
    {
        work += units;
        CancellationToken.ThrowIfCancellationRequested();
        if (work > workBudget)
        {
            throw new OutOfBudget("the proof search used up its budget of " + workBudget.ToString(CultureInfo.InvariantCulture) + " steps");
        }
    }

    public string Text()
    {
        var builder = new StringBuilder();
        foreach (string line in lines)
        {
            builder.Append(line).Append('\n');
        }

        return builder.ToString();
    }

    public static bool HasQuotientBounds(string certificate) =>
        certificate.Contains(" divbound #", StringComparison.Ordinal);

    public static KernelResult Check(Formula goal, IReadOnlyList<Formula> assumptions, string certificate, int stepBudget)
    {
        string[] premises = [.. assumptions.Select(static assumption => assumption.Text)];
        KernelResult primary = ProofKernel.Check(goal.Text, premises, certificate, stepBudget);
        if (!primary.IsAccepted || !HasQuotientBounds(certificate))
        {
            return primary;
        }

        SecondResult second = SecondChecker.Check(goal.Text, premises, certificate, stepBudget);
        return second.Accepted
            ? primary
            : new KernelResult(KernelVerdict.Refused, second.Step, "the second kernel refused the certificate: " + second.Reason);
    }

    public static string Ref(int step) => "#" + step.ToString(CultureInfo.InvariantCulture);
}
