using System.Numerics;

namespace Agni.Prover;

internal static class PolyForm
{
    public const int MaxDegree = 16;

    public const int MaxMonomials = 2_000;

    public const int MaxBits = 13_000;

    private const char Separator = '\u001f';

    public static LinearForm? Of(Term term, Dictionary<string, Term> monomials)
    {
        ArgumentNullException.ThrowIfNull(term);
        LinearForm? form = Build(term, monomials);
        return form is not null && Fits(form) ? form : null;
    }

    public static (LinearForm Form, bool Equality)? Literal(Formula fact, Dictionary<string, Term> monomials)
    {
        ArgumentNullException.ThrowIfNull(fact);
        bool negated = fact.Kind == FormulaKind.Not;
        Formula atom = negated ? fact.A : fact;
        if (!(atom.Kind is FormulaKind.AtMost or FormulaKind.Below || (atom.Kind == FormulaKind.Equal && !negated)))
        {
            return null;
        }

        LinearForm? left = Of(negated ? atom.Right : atom.Left, monomials);
        LinearForm? right = Of(negated ? atom.Left : atom.Right, monomials);
        if (left is null || right is null)
        {
            return null;
        }

        left.Add(right, BigInteger.MinusOne);
        bool strict = negated ? atom.Kind == FormulaKind.AtMost : atom.Kind == FormulaKind.Below;
        if (strict)
        {
            left.Constant += BigInteger.One;
        }

        return Fits(left) ? (left, atom.Kind == FormulaKind.Equal) : null;
    }

    public static int Degree(string monomial) => monomial.Split(Separator).Length;

    public static int Degree(LinearForm form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return form.Coefficients.Keys.Select(Degree).DefaultIfEmpty(0).Max();
    }

    public static IEnumerable<string> AtomsOf(string monomial) => monomial.Split(Separator);

    public static LinearForm? Times(LinearForm a, LinearForm b, Dictionary<string, Term> monomials)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var result = new LinearForm { Constant = a.Constant * b.Constant };
        foreach ((string left, BigInteger c) in a.Coefficients)
        {
            Accumulate(result, left, c * b.Constant);
            foreach ((string right, BigInteger d) in b.Coefficients)
            {
                string? key = Join(left, right, monomials);
                if (key is null)
                {
                    return null;
                }

                Accumulate(result, key, c * d);
            }
        }

        foreach ((string right, BigInteger d) in b.Coefficients)
        {
            Accumulate(result, right, a.Constant * d);
        }

        return Fits(result) ? result : null;
    }

    public static LinearForm Normalised(LinearForm form)
    {
        ArgumentNullException.ThrowIfNull(form);
        BigInteger divisor = BigInteger.Zero;
        foreach (BigInteger coefficient in form.Coefficients.Values)
        {
            divisor = BigInteger.GreatestCommonDivisor(divisor, coefficient);
        }

        if (divisor <= BigInteger.One)
        {
            return form.Scaled(BigInteger.One);
        }

        var result = new LinearForm();
        foreach ((string key, BigInteger coefficient) in form.Coefficients)
        {
            result.Coefficients.Add(key, coefficient / divisor);
        }

        BigInteger quotient = BigInteger.DivRem(form.Constant, divisor, out BigInteger remainder);
        result.Constant = remainder.Sign > 0 ? quotient + 1 : quotient;
        return result;
    }

    public static Term ToTerm(LinearForm form, Dictionary<string, Term> monomials)
    {
        ArgumentNullException.ThrowIfNull(form);
        Term? sum = null;
        foreach ((string key, BigInteger coefficient) in form.Coefficients)
        {
            Term monomial = monomials[key];
            Term part = coefficient.IsOne ? monomial : Term.Exact(TermKind.Multiply, Term.Number(coefficient), monomial);
            sum = sum is null ? part : Term.Exact(TermKind.Add, sum, part);
        }

        if (sum is null)
        {
            return Term.Number(form.Constant);
        }

        return form.Constant.IsZero ? sum : Term.Exact(TermKind.Add, sum, Term.Number(form.Constant));
    }

    public static bool Huge(LinearForm form, BigInteger limit)
    {
        ArgumentNullException.ThrowIfNull(form);
        return BigInteger.Abs(form.Constant) >= limit || form.Coefficients.Values.Any(c => BigInteger.Abs(c) >= limit);
    }

    private static LinearForm? Build(Term term, Dictionary<string, Term> monomials)
    {
        switch (term.Kind)
        {
            case TermKind.Number:
                return new LinearForm { Constant = term.Value };
            case TermKind.Add or TermKind.Subtract:
            {
                LinearForm? left = Build(term.Args[0], monomials);
                LinearForm? right = left is null ? null : Build(term.Args[1], monomials);
                if (left is null || right is null)
                {
                    return null;
                }

                left.Add(right, term.Kind == TermKind.Add ? BigInteger.One : BigInteger.MinusOne);
                return left;
            }

            case TermKind.Multiply:
            {
                LinearForm? left = Build(term.Args[0], monomials);
                LinearForm? right = left is null ? null : Build(term.Args[1], monomials);
                return left is null || right is null ? null : Times(left, right, monomials);
            }

            default:
            {
                monomials.TryAdd(term.Text, term);
                var form = new LinearForm();
                form.Coefficients.Add(term.Text, BigInteger.One);
                return form;
            }
        }
    }

    private static string? Join(string left, string right, Dictionary<string, Term> monomials)
    {
        string[] parts = [.. AtomsOf(left).Concat(AtomsOf(right)).Order(StringComparer.Ordinal)];
        if (parts.Length > MaxDegree)
        {
            return null;
        }

        string key = string.Join(Separator, parts);
        if (!monomials.ContainsKey(key))
        {
            Term product = monomials[parts[^1]];
            for (int i = parts.Length - 2; i >= 0; i--)
            {
                product = Term.Exact(TermKind.Multiply, monomials[parts[i]], product);
            }

            monomials.Add(key, product);
        }

        return key;
    }

    private static void Accumulate(LinearForm form, string key, BigInteger value)
    {
        if (value.IsZero)
        {
            return;
        }

        BigInteger sum = (form.Coefficients.TryGetValue(key, out BigInteger existing) ? existing : BigInteger.Zero) + value;
        if (sum.IsZero)
        {
            form.Coefficients.Remove(key);
        }
        else
        {
            form.Coefficients[key] = sum;
        }
    }

    private static bool Fits(LinearForm form)
    {
        if (form.Coefficients.Count + (form.Constant.IsZero ? 0 : 1) > MaxMonomials)
        {
            return false;
        }

        return BigInteger.Abs(form.Constant).GetBitLength() < MaxBits && form.Coefficients.Values.All(static c => BigInteger.Abs(c).GetBitLength() < MaxBits);
    }
}
