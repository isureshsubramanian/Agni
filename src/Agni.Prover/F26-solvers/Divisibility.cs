using System.Numerics;

namespace Agni.Prover;

internal sealed record Rounded(Term Divisor, LinearForm Quotient, IReadOnlyList<(int Step, Term Factor)> Uses);

internal static class Divisibility
{
    private const int MostDivisions = 8;

    private const int MostCandidates = 6;

    private const int MostDepth = 4;

    private const int MostTries = 64;

    private sealed record Division(int Step, Term Dividend, Term Divisor, Term Quotient, Term Remainder, int? Zero);

    private sealed record Rule(string Atom, LinearForm Replacement, int Step, int Zero);

    public static List<Rounded> Candidates(IReadOnlyList<(int Step, Formula Fact)> literals, Dictionary<string, Term> monomials)
    {
        List<Division> divisions = Divisions(literals);
        var found = new List<Rounded>();
        if (!divisions.Exists(static d => !d.Divisor.IsNumber))
        {
            return found;
        }

        var rules = new List<Rule>();
        foreach (Division division in divisions)
        {
            if (division.Zero is int zero
                && SingleAtom(division.Dividend, monomials) is string atom
                && PolyForm.Of(Term.Exact(TermKind.Multiply, division.Divisor, division.Quotient), monomials) is { } replacement)
            {
                rules.Add(new Rule(atom, replacement, division.Step, zero));
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Division division in divisions.Where(static d => d.Zero is null))
        {
            if (Target(division, rules, monomials) is { } rounded && seen.Add(rounded.Divisor.Text + "|" + rounded.Quotient.Key()))
            {
                found.Add(rounded);
            }
        }

        foreach (Division division in divisions.Where(static d => !d.Divisor.IsNumber))
        {
            LinearForm quotient = Atom(division.Quotient, monomials);
            if (seen.Add(division.Divisor.Text + "|" + quotient.Key()))
            {
                found.Add(new Rounded(division.Divisor, quotient, []));
            }
        }

        return [.. found.Take(MostCandidates)];
    }

    private static List<Division> Divisions(IReadOnlyList<(int Step, Formula Fact)> literals)
    {
        var zeros = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((int step, Formula fact) in literals)
        {
            if (fact.Kind == FormulaKind.Equal && Zero(fact.Left, fact.Right) is Term remainder)
            {
                zeros.TryAdd(remainder.Text, step);
            }
        }

        var found = new List<Division>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach ((int step, Formula fact) in literals)
        {
            if (found.Count < MostDivisions
                && fact.Kind == FormulaKind.Equal
                && fact.Right is { Kind: TermKind.Add } sum
                && sum.Args[0] is { Kind: TermKind.Multiply } product
                && product.Args[1] is { Kind: TermKind.Divide } quotient
                && sum.Args[1] is { Kind: TermKind.Remainder } remainder
                && quotient.Args[0].Equals(fact.Left) && remainder.Args[0].Equals(fact.Left)
                && quotient.Args[1].Equals(product.Args[0]) && remainder.Args[1].Equals(product.Args[0])
                && !(product.Args[0].IsNumber && product.Args[0].Value.IsZero)
                && seen.Add(remainder.Text))
            {
                found.Add(new Division(step, fact.Left, product.Args[0], quotient, remainder, zeros.TryGetValue(remainder.Text, out int zero) ? zero : null));
            }
        }

        return found;
    }

    private static Term? Zero(Term left, Term right) =>
        left.Kind == TermKind.Remainder && right.IsNumber && right.Value.IsZero ? left
        : right.Kind == TermKind.Remainder && left.IsNumber && left.Value.IsZero ? right
        : null;

    private static string? SingleAtom(Term term, Dictionary<string, Term> monomials) =>
        PolyForm.Of(term, monomials) is { Constant.IsZero: true, Coefficients.Count: 1 } form
        && form.Coefficients.First() is { Value.IsOne: true } only
        && PolyForm.Degree(only.Key) == 1
            ? only.Key
            : null;

    private static LinearForm Atom(Term term, Dictionary<string, Term> monomials)
    {
        monomials.TryAdd(term.Text, term);
        var form = new LinearForm();
        form.Coefficients.Add(term.Text, BigInteger.One);
        return form;
    }

    private static Rounded? Target(Division division, List<Rule> rules, Dictionary<string, Term> monomials)
    {
        string? divisorAtom = division.Divisor.IsNumber ? null : SingleAtom(division.Divisor, monomials);
        if ((!division.Divisor.IsNumber && divisorAtom is null) || PolyForm.Of(division.Dividend, monomials) is not { } dividend)
        {
            return null;
        }

        var divider = new Divider(division.Divisor, divisorAtom, rules, monomials);
        var uses = new List<(int Step, Term Factor)>();
        if (!divider.Rewrite(dividend, uses, 0, out LinearForm? rewritten) || divider.Divide(rewritten) is not { } multiple)
        {
            return null;
        }

        multiple.Add(Atom(division.Quotient, monomials), BigInteger.MinusOne);
        return multiple.HasAtoms ? new Rounded(division.Divisor, multiple, uses) : null;
    }

    private sealed class Divider(Term divisor, string? atom, List<Rule> rules, Dictionary<string, Term> monomials)
    {
        private int tries;

        public bool Rewrite(LinearForm form, List<(int Step, Term Factor)> uses, int depth, out LinearForm result)
        {
            result = form;
            if (++tries > MostTries)
            {
                return false;
            }

            if (!Divisible(form.Constant, null))
            {
                return false;
            }

            KeyValuePair<string, BigInteger>? stuck = null;
            foreach (KeyValuePair<string, BigInteger> monomial in form.Coefficients)
            {
                if (!Divisible(monomial.Value, monomial.Key))
                {
                    stuck = monomial;
                    break;
                }
            }

            if (stuck is not { } open)
            {
                return true;
            }

            if (depth >= MostDepth)
            {
                return false;
            }

            string[] atoms = [.. PolyForm.AtomsOf(open.Key)];
            foreach (string name in atoms.Distinct(StringComparer.Ordinal))
            {
                foreach (Rule rule in rules.Where(r => string.Equals(r.Atom, name, StringComparison.Ordinal)))
                {
                    if (Without(atoms, name) is not { } rest || PolyForm.Times(rest, rule.Replacement, monomials) is not { } replaced)
                    {
                        continue;
                    }

                    var next = form.Scaled(BigInteger.One);
                    next.Coefficients.Remove(open.Key);
                    next.Add(replaced, open.Value);
                    Term factor = PolyForm.ToTerm(rest, monomials);
                    int mark = uses.Count;
                    if (rest.HasAtoms)
                    {
                        uses.Add((rule.Step, factor));
                        uses.Add((rule.Zero, factor));
                    }

                    if (Rewrite(next, uses, depth + 1, out result))
                    {
                        return true;
                    }

                    uses.RemoveRange(mark, uses.Count - mark);
                }
            }

            result = form;
            return false;
        }

        public LinearForm? Divide(LinearForm form)
        {
            var result = new LinearForm();
            if (divisor.IsNumber)
            {
                result.Constant = form.Constant / divisor.Value;
                foreach ((string key, BigInteger value) in form.Coefficients)
                {
                    result.Coefficients.Add(key, value / divisor.Value);
                }

                return result;
            }

            foreach ((string key, BigInteger value) in form.Coefficients)
            {
                if (Without([.. PolyForm.AtomsOf(key)], atom!) is not { } rest)
                {
                    return null;
                }

                result.Add(rest, value);
            }

            return result;
        }

        private bool Divisible(BigInteger value, string? key) =>
            divisor.IsNumber ? (value % divisor.Value).IsZero : value.IsZero || (key is not null && PolyForm.AtomsOf(key).Contains(atom, StringComparer.Ordinal));

        private LinearForm? Without(string[] atoms, string name)
        {
            int at = Array.IndexOf(atoms, name);
            if (at < 0)
            {
                return null;
            }

            LinearForm? rest = new() { Constant = BigInteger.One };
            for (int i = 0; i < atoms.Length && rest is not null; i++)
            {
                if (i != at)
                {
                    rest = PolyForm.Times(rest, Atom(monomials[atoms[i]], monomials), monomials);
                }
            }

            return rest;
        }
    }
}
