using System.Numerics;
using Agni.Prover;

namespace Agni.Obligations;

internal static class Beyond
{
    public static bool Overflows(Term value, IReadOnlyList<Formula> facts)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Any(static f => f.Kind == FormulaKind.False))
        {
            return false;
        }

        var form = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
        var tied = new HashSet<string>(StringComparer.Ordinal);
        var sum = new LinearSum();
        Split(value, BigInteger.One, form, tied, sum);
        var candidates = form.Where(p => !p.Value.IsZero && !tied.Contains(p.Key)).Select(static p => p.Key).ToList();
        if (candidates.Count == 0)
        {
            return false;
        }

        HashSet<string> free = Free(candidates, facts);
        foreach (string name in free)
        {
            BigInteger c = form[name];
            if (BigInteger.Abs(c) >= 2)
            {
                return true;
            }

            var others = form.Where(p => !p.Value.IsZero && !string.Equals(p.Key, name, StringComparison.Ordinal)).Select(static p => p.Key).ToList();
            if (others.Any(free.Contains))
            {
                return true;
            }

            if (others.Count > 0 || sum.Opaque)
            {
                continue;
            }

            if (c.IsOne ? !sum.Constant.IsZero : sum.Constant != BigInteger.MinusOne)
            {
                return true;
            }
        }

        return false;
    }

    private static HashSet<string> Free(List<string> candidates, IReadOnlyList<Formula> facts)
    {
        var ranges = candidates.ToDictionary(static n => Ranges.Int(Term.Name(n)).Text, static n => n, StringComparer.Ordinal);
        var free = new HashSet<string>(candidates, StringComparer.Ordinal);
        foreach (Formula fact in facts)
        {
            if (free.Count == 0)
            {
                break;
            }

            if (ranges.ContainsKey(fact.Text) || !free.Any(n => fact.Text.Contains(n, StringComparison.Ordinal)))
            {
                continue;
            }

            foreach (string name in Logic.NamesOf(fact))
            {
                free.Remove(name);
            }
        }

        return free;
    }

    private static void Split(Term term, BigInteger factor, Dictionary<string, BigInteger> form, HashSet<string> tied, LinearSum sum)
    {
        switch (term.Kind)
        {
            case TermKind.Number:
                sum.Constant += factor * term.Value;
                return;
            case TermKind.Name:
                form[term.Text] = (form.TryGetValue(term.Text, out BigInteger known) ? known : BigInteger.Zero) + factor;
                return;
            case TermKind.Add:
                Split(term.Args[0], factor, form, tied, sum);
                Split(term.Args[1], factor, form, tied, sum);
                return;
            case TermKind.Subtract:
                Split(term.Args[0], factor, form, tied, sum);
                Split(term.Args[1], -factor, form, tied, sum);
                return;
            case TermKind.Multiply when term.Args[0].IsNumber:
                Split(term.Args[1], factor * term.Args[0].Value, form, tied, sum);
                return;
            case TermKind.Multiply when term.Args[1].IsNumber:
                Split(term.Args[0], factor * term.Args[1].Value, form, tied, sum);
                return;
            default:
                sum.Opaque = true;
                foreach (Term part in Logic.SubTerms(term))
                {
                    if (part.Kind == TermKind.Name)
                    {
                        tied.Add(part.Text);
                    }
                }

                return;
        }
    }

    private sealed class LinearSum
    {
        public BigInteger Constant { get; set; }

        public bool Opaque { get; set; }
    }
}
