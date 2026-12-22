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

    private readonly List<string> cited = [string.Empty];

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
        fork.cited.Clear();
        fork.cited.AddRange(cited);
        return fork;
    }

    public void Adopt(CertificateWriter fork)
    {
        ArgumentNullException.ThrowIfNull(fork);
        lines.Clear();
        lines.AddRange(fork.lines);
        cited.Clear();
        cited.AddRange(fork.cited);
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
        cited.Add(arguments);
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
        cited.Add(cited[step]);
        Spend(1);
        return next;
    }

    public void Truncate(int steps)
    {
        if (steps < lines.Count - 1)
        {
            lines.RemoveRange(steps + 1, lines.Count - 1 - steps);
            cited.RemoveRange(steps + 1, cited.Count - 1 - steps);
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

    public string Trimmed()
    {
        int last = lines.Count - 1;
        var used = new bool[lines.Count];
        if (last >= 1)
        {
            used[1] = true;
            used[last] = true;
        }

        for (int step = 1; step <= last; step++)
        {
            string rule = RuleOf(step);
            if (string.Equals(rule, "mulbound", StringComparison.Ordinal))
            {
                return Text();
            }

            used[step] |= string.Equals(rule, "hyp", StringComparison.Ordinal);
        }

        for (int step = last; step >= 1; step--)
        {
            if (!used[step])
            {
                continue;
            }

            foreach (string word in cited[step].Split(' '))
            {
                if (!word.Contains('#', StringComparison.Ordinal))
                {
                    continue;
                }

                if (CitedStep(word) is not int earlier || earlier >= step)
                {
                    return Text();
                }

                used[earlier] = true;
            }
        }

        var renumbered = new int[lines.Count];
        int kept = 0;
        for (int step = 1; step <= last; step++)
        {
            if (used[step])
            {
                renumbered[step] = ++kept;
            }
        }

        if (kept == last)
        {
            return Text();
        }

        var builder = new StringBuilder();
        builder.Append(Header).Append('\n');
        for (int step = 1; step <= last; step++)
        {
            if (!used[step])
            {
                continue;
            }

            string line = lines[step];
            string number = step.ToString(CultureInfo.InvariantCulture);
            string rule = RuleOf(step);
            string arguments = cited[step];
            int restStart = number.Length + 1 + rule.Length + (arguments.Length == 0 ? 0 : 1 + arguments.Length);
            builder.Append(renumbered[step].ToString(CultureInfo.InvariantCulture)).Append(' ').Append(rule);
            if (arguments.Length > 0)
            {
                builder.Append(' ').Append(string.Join(' ', arguments.Split(' ').Select(word =>
                    word.Contains('#', StringComparison.Ordinal) ? Ref(renumbered[CitedStep(word) ?? 0]) : word)));
            }

            builder.Append(line.AsSpan(restStart)).Append('\n');
        }

        return builder.ToString();
    }

    private string RuleOf(int step)
    {
        string line = lines[step];
        int start = line.IndexOf(' ', StringComparison.Ordinal) + 1;
        return line[start..line.IndexOf(' ', start)];
    }

    private static int? CitedStep(string word) =>
        word.Length is >= 2 and <= 10 && word[0] == '#' && word[1] != '0' && word.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0
            ? int.Parse(word.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture)
            : null;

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
