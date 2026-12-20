using System.Globalization;
using System.Numerics;

namespace Agni.Prover;

internal sealed partial class Refuter
{
    private const int MaxProductDigits = 1000;

    private const int TighterDigits = 6;

    private readonly HashSet<string> products = new(StringComparer.Ordinal);

    public IReadOnlySet<string> Products => products;

    private bool BoundProducts(Branch branch, Queue<(int Step, Formula Fact)> queue)
    {
        var found = new List<Term>();
        foreach ((_, Formula fact) in branch.Literals)
        {
            foreach (Term term in Logic.TermsOf(fact))
            {
                if (Logic.IsProduct(term) && !found.Contains(term))
                {
                    found.Add(term);
                }
            }
        }

        bool progress = false;
        foreach (Term product in found.OrderBy(static t => t.Text.Length).ThenBy(static t => t.Text, StringComparer.Ordinal))
        {
            string attempt = product.Text + "|" + branch.Literals.Count.ToString(CultureInfo.InvariantCulture);
            if (!branch.Tried.Add(attempt))
            {
                continue;
            }

            if (Bound(branch, product) is { } fact)
            {
                queue.Enqueue(fact);
                progress = true;
            }
        }

        return progress;
    }

    private (int Step, Formula Fact)? Bound(Branch branch, Term product)
    {
        Term a = product.Args[0];
        Term b = product.Args[1];
        if (Range(branch, a) is not ({ } l, { } h) || Range(branch, b) is not ({ } m, { } k))
        {
            return null;
        }

        BigInteger[] corners = [l * m, l * k, h * m, h * k];
        BigInteger least = corners.Min();
        BigInteger most = corners.Max();
        if (Digits(least) > MaxProductDigits || Digits(most) > MaxProductDigits)
        {
            return null;
        }

        if (branch.Bounded.TryGetValue(product.Text, out var known) && Digits(most - least) >= Digits(known.Most - known.Least) - TighterDigits)
        {
            return null;
        }

        int mark = writer.Steps;
        if (Limit(branch, Formula.AtMost(Term.Number(l), a)) is not int lowA
            || Limit(branch, Formula.AtMost(a, Term.Number(h))) is not int highA
            || Limit(branch, Formula.AtMost(Term.Number(m), b)) is not int lowB
            || Limit(branch, Formula.AtMost(b, Term.Number(k))) is not int highB)
        {
            writer.Truncate(mark);
            return null;
        }

        Formula bounds = Formula.And(Formula.AtMost(Term.Number(least), product), Formula.AtMost(product, Term.Number(most)));
        string refs = string.Join(' ', new[] { lowA, highA, lowB, highB }.Select(CertificateWriter.Ref));
        int step = writer.Add("mulbound", refs, bounds);
        products.Add(product.Text);
        branch.Bounded[product.Text] = branch.Bounded.TryGetValue(product.Text, out var before)
            ? (BigInteger.Max(least, before.Least), BigInteger.Min(most, before.Most))
            : (least, most);
        return (step, bounds);
    }

    private (BigInteger? Low, BigInteger? High) Range(Branch branch, Term side)
    {
        var scratch = new CertificateWriter(int.MaxValue, Math.Max(writer.Remaining, 1), writer.CancellationToken);
        try
        {
            return new Elimination(scratch, products).Range(branch.Literals, side);
        }
        catch (OutOfBudget)
        {
            return (null, null);
        }
        finally
        {
            writer.Spend(scratch.Work);
        }
    }

    private int? Limit(Branch branch, Formula limit) => Limit(writer, branch, limit);

    private int? Limit(CertificateWriter target, Branch branch, Formula limit)
    {
        if (branch.Seen.TryGetValue(limit.Text, out int known))
        {
            return known;
        }

        Formula denied = Formula.Not(limit);
        int assumed = target.Add("assume", string.Empty, denied);
        if (new Elimination(target, products).Refute(branch.Literals.Append((assumed, denied))) is not int contradiction)
        {
            return null;
        }

        int closed = target.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), Formula.Not(denied));
        return target.Add("notnot", CertificateWriter.Ref(closed), limit);
    }

    private static int Digits(BigInteger value) => BigInteger.Abs(value).ToString(CultureInfo.InvariantCulture).Length;
}
