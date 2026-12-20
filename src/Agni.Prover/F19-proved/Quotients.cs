using System.Globalization;
using System.Numerics;

namespace Agni.Prover;

internal sealed partial class Refuter
{
    private const int QuotientShare = 4;

    private const long QuotientWork = 20_000;

    private const long QuotientWorkTotal = 100_000;

    private long quotientWork;

    private bool BoundQuotients(Branch branch, Queue<(int Step, Formula Fact)> queue)
    {
        IEnumerable<Term> quotients = branch.Literals
            .SelectMany(static entry => Logic.TermsOf(entry.Fact))
            .Where(static term => term.Kind == TermKind.Divide && !term.Args[1].IsNumber)
            .Distinct();
        bool progress = false;
        foreach (Term quotient in quotients)
        {
            if (branch.BoundedQuotients.Contains(quotient.Text)
                || !branch.Tried.Add(quotient.Text + "|" + branch.Literals.Count.ToString(CultureInfo.InvariantCulture)))
            {
                continue;
            }

            if (QuotientBounds(branch, quotient) is { } fact)
            {
                branch.BoundedQuotients.Add(quotient.Text);
                queue.Enqueue(fact);
                progress = true;
            }
        }

        return progress;
    }

    private (int Step, Formula Fact)? QuotientBounds(Branch branch, Term quotient)
    {
        long allowance = Math.Min(Math.Min(writer.Remaining / QuotientShare, QuotientWork), QuotientWorkTotal - quotientWork);
        if (allowance <= 0)
        {
            return null;
        }

        CertificateWriter fork = writer.Fork(allowance);
        long before = fork.Work;
        try
        {
            if (QuotientBounds(fork, branch, quotient) is { } found)
            {
                writer.Adopt(fork);
                return found;
            }
        }
        catch (OutOfBudget)
        {
        }
        finally
        {
            quotientWork += fork.Work - before;
        }

        return null;
    }

    private (int Step, Formula Fact)? QuotientBounds(CertificateWriter fork, Branch branch, Term quotient)
    {
        Term dividend = quotient.Args[0];
        Term divisor = quotient.Args[1];
        Term zero = Term.Number(BigInteger.Zero);
        if (new Elimination(fork, products).Range(branch.Literals, divisor) is not ({ } least, _) || least < BigInteger.One)
        {
            return null;
        }

        bool? sign = new Elimination(fork, products).Range(branch.Literals, dividend) switch
        {
            ({ } low, _) when low >= BigInteger.Zero => true,
            (_, { } high) when high <= BigInteger.Zero => false,
            _ => null,
        };
        if (sign is not bool nonnegative
            || Limit(fork, branch, Formula.AtMost(Term.Number(BigInteger.One), divisor)) is not int positive
            || Limit(fork, branch, nonnegative ? Formula.AtMost(zero, dividend) : Formula.AtMost(dividend, zero)) is not int known)
        {
            return null;
        }

        Formula bounds = Formula.And(
            Formula.AtMost(nonnegative ? zero : dividend, quotient),
            Formula.AtMost(quotient, nonnegative ? dividend : zero));
        return (fork.Add("divbound", Refs(positive, known), bounds), bounds);
    }
}
