using System.Globalization;
using System.Numerics;
using System.Text;

namespace Agni.Algebra;

public sealed class Monomial : IEquatable<Monomial>
{
    private readonly int[] exponents;

    private Monomial(int[] exponents, int degree)
    {
        this.exponents = exponents;
        Degree = degree;
    }

    public static Monomial One { get; } = new([], 0);

    public static IComparer<Monomial> Grevlex { get; } = new GrevlexComparer();

    public int Degree { get; }

    public int VariableCount => exponents.Length;

    public bool IsOne => exponents.Length == 0;

    public static Monomial Variable(int index) => Power(index, 1);

    public static Monomial Power(int index, int exponent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(exponent);
        if (exponent == 0)
        {
            return One;
        }

        var result = new int[index + 1];
        result[index] = exponent;
        return new Monomial(result, exponent);
    }

    public static Monomial FromExponents(IReadOnlyList<int> exponents)
    {
        ArgumentNullException.ThrowIfNull(exponents);
        int length = exponents.Count;
        while (length > 0 && exponents[length - 1] == 0)
        {
            length--;
        }

        var result = new int[length];
        int degree = 0;
        for (int i = 0; i < length; i++)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(exponents[i]);
            result[i] = exponents[i];
            degree = checked(degree + exponents[i]);
        }

        return length == 0 ? One : new Monomial(result, degree);
    }

    public static Monomial operator *(Monomial left, Monomial right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.IsOne)
        {
            return right;
        }

        if (right.IsOne)
        {
            return left;
        }

        var result = new int[Math.Max(left.exponents.Length, right.exponents.Length)];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = checked(left.ExponentOf(i) + right.ExponentOf(i));
        }

        return new Monomial(result, checked(left.Degree + right.Degree));
    }

    public static bool operator ==(Monomial? left, Monomial? right) => left is null ? right is null : left.Equals(right);

    public static bool operator !=(Monomial? left, Monomial? right) => !(left == right);

    public static Monomial Multiply(Monomial left, Monomial right) => left * right;

    public static Monomial Lcm(Monomial left, Monomial right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var result = new int[Math.Max(left.exponents.Length, right.exponents.Length)];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = Math.Max(left.ExponentOf(i), right.ExponentOf(i));
        }

        return FromExponents(result);
    }

    public int ExponentOf(int index) => index >= 0 && index < exponents.Length ? exponents[index] : 0;

    public bool Divides(Monomial other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (exponents.Length > other.exponents.Length)
        {
            return false;
        }

        for (int i = 0; i < exponents.Length; i++)
        {
            if (exponents[i] > other.exponents[i])
            {
                return false;
            }
        }

        return true;
    }

    public Monomial DivideInto(Monomial multiple)
    {
        ArgumentNullException.ThrowIfNull(multiple);
        if (!Divides(multiple))
        {
            throw new ArgumentException($"{this} does not divide {multiple}.", nameof(multiple));
        }

        var result = new int[multiple.exponents.Length];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = multiple.exponents[i] - ExponentOf(i);
        }

        return FromExponents(result);
    }

    public bool Equals(Monomial? other) => other is not null && exponents.AsSpan().SequenceEqual(other.exponents);

    public override bool Equals(object? obj) => obj is Monomial other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (int exponent in exponents)
        {
            hash.Add(exponent);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => Write(Poly.DefaultName);

    public string Write(Func<int, string> name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (IsOne)
        {
            return "1";
        }

        var parts = new List<string>();
        for (int i = 0; i < exponents.Length; i++)
        {
            if (exponents[i] == 1)
            {
                parts.Add(name(i));
            }
            else if (exponents[i] > 1)
            {
                parts.Add(name(i) + "^" + exponents[i].ToString(CultureInfo.InvariantCulture));
            }
        }

        return string.Join('*', parts);
    }

    private sealed class GrevlexComparer : IComparer<Monomial>
    {
        public int Compare(Monomial? x, Monomial? y)
        {
            ArgumentNullException.ThrowIfNull(x);
            ArgumentNullException.ThrowIfNull(y);
            if (x.Degree != y.Degree)
            {
                return x.Degree.CompareTo(y.Degree);
            }

            for (int i = Math.Max(x.exponents.Length, y.exponents.Length) - 1; i >= 0; i--)
            {
                int difference = x.ExponentOf(i) - y.ExponentOf(i);
                if (difference != 0)
                {
                    return difference < 0 ? 1 : -1;
                }
            }

            return 0;
        }
    }
}

public sealed record Term(Monomial Monomial, Rational Coefficient);

public sealed class Poly : IEquatable<Poly>
{
    private readonly Term[] terms;

    private Poly(Term[] terms)
    {
        this.terms = terms;
    }

    public static Poly Zero { get; } = new([]);

    public static Poly One { get; } = Constant(Rational.One);

    public static Func<int, string> DefaultName { get; } = static i => "x" + i.ToString(CultureInfo.InvariantCulture);

    public IReadOnlyList<Term> Terms => terms;

    public bool IsZero => terms.Length == 0;

    public bool IsConstant => terms.Length == 0 || (terms.Length == 1 && terms[0].Monomial.IsOne);

    public int TotalDegree => terms.Length == 0 ? -1 : terms.Max(static t => t.Monomial.Degree);

    public Term LeadingTerm => terms.Length > 0 ? terms[0] : throw new InvalidOperationException("The zero polynomial has no leading term.");

    public Monomial LeadingMonomial => LeadingTerm.Monomial;

    public Rational LeadingCoefficient => LeadingTerm.Coefficient;

    public Rational ConstantTerm => terms.Length > 0 && terms[^1].Monomial.IsOne ? terms[^1].Coefficient : Rational.Zero;

    public int VariableCount => terms.Length == 0 ? 0 : terms.Max(static t => t.Monomial.VariableCount);

    public static Poly Constant(Rational value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.IsZero ? Zero : new Poly([new Term(Monomial.One, value)]);
    }

    public static Poly Variable(int index) => new([new Term(Monomial.Variable(index), Rational.One)]);

    public static Poly FromTerm(Monomial monomial, Rational coefficient)
    {
        ArgumentNullException.ThrowIfNull(monomial);
        ArgumentNullException.ThrowIfNull(coefficient);
        return coefficient.IsZero ? Zero : new Poly([new Term(monomial, coefficient)]);
    }

    public static Poly FromTerms(IEnumerable<Term> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        var sum = new SortedDictionary<Monomial, Rational>(Monomial.Grevlex);
        foreach (Term term in terms)
        {
            Accumulate(sum, term.Monomial, term.Coefficient);
        }

        return Collect(sum);
    }

    public static Poly Parse(string text, IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(names);
        return new Reader(text, names).ReadWhole();
    }

    public static Poly operator +(Poly left, Poly right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.IsZero)
        {
            return right;
        }

        if (right.IsZero)
        {
            return left;
        }

        var result = new List<Term>(left.terms.Length + right.terms.Length);
        int i = 0;
        int j = 0;
        while (i < left.terms.Length && j < right.terms.Length)
        {
            int order = Monomial.Grevlex.Compare(left.terms[i].Monomial, right.terms[j].Monomial);
            if (order > 0)
            {
                result.Add(left.terms[i++]);
            }
            else if (order < 0)
            {
                result.Add(right.terms[j++]);
            }
            else
            {
                Rational sum = left.terms[i].Coefficient + right.terms[j].Coefficient;
                if (!sum.IsZero)
                {
                    result.Add(new Term(left.terms[i].Monomial, sum));
                }

                i++;
                j++;
            }
        }

        while (i < left.terms.Length)
        {
            result.Add(left.terms[i++]);
        }

        while (j < right.terms.Length)
        {
            result.Add(right.terms[j++]);
        }

        return result.Count == 0 ? Zero : new Poly([.. result]);
    }

    public static Poly operator -(Poly value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Scale(Rational.MinusOne);
    }

    public static Poly operator -(Poly left, Poly right) => left + (-right);

    public static Poly operator *(Poly left, Poly right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.IsZero || right.IsZero)
        {
            return Zero;
        }

        var sum = new SortedDictionary<Monomial, Rational>(Monomial.Grevlex);
        foreach (Term a in left.terms)
        {
            foreach (Term b in right.terms)
            {
                Accumulate(sum, a.Monomial * b.Monomial, a.Coefficient * b.Coefficient);
            }
        }

        return Collect(sum);
    }

    public static bool operator ==(Poly? left, Poly? right) => left is null ? right is null : left.Equals(right);

    public static bool operator !=(Poly? left, Poly? right) => !(left == right);

    public static Poly Add(Poly left, Poly right) => left + right;

    public static Poly Subtract(Poly left, Poly right) => left - right;

    public static Poly Multiply(Poly left, Poly right) => left * right;

    public static Poly Negate(Poly value) => -value;

    public Poly Scale(Rational factor)
    {
        ArgumentNullException.ThrowIfNull(factor);
        if (factor.IsZero)
        {
            return Zero;
        }

        if (factor == Rational.One)
        {
            return this;
        }

        return new Poly([.. terms.Select(t => new Term(t.Monomial, t.Coefficient * factor))]);
    }

    public Poly MultiplyTerm(Monomial monomial, Rational coefficient)
    {
        ArgumentNullException.ThrowIfNull(monomial);
        ArgumentNullException.ThrowIfNull(coefficient);
        if (coefficient.IsZero)
        {
            return Zero;
        }

        return new Poly([.. terms.Select(t => new Term(t.Monomial * monomial, t.Coefficient * coefficient))]);
    }

    public Poly Power(int exponent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(exponent);
        Poly result = One;
        for (int i = 0; i < exponent; i++)
        {
            result *= this;
        }

        return result;
    }

    public Poly MakeMonic() => IsZero ? this : Scale(LeadingCoefficient.Inverse());

    public Rational CoefficientOf(Monomial monomial)
    {
        ArgumentNullException.ThrowIfNull(monomial);
        foreach (Term term in terms)
        {
            if (term.Monomial == monomial)
            {
                return term.Coefficient;
            }
        }

        return Rational.Zero;
    }

    public BigInteger DenominatorLcm()
    {
        BigInteger lcm = BigInteger.One;
        foreach (Term term in terms)
        {
            BigInteger denominator = term.Coefficient.Denominator;
            lcm = lcm / BigInteger.GreatestCommonDivisor(lcm, denominator) * denominator;
        }

        return lcm;
    }

    public Rational Evaluate(IReadOnlyList<Rational> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Rational total = Rational.Zero;
        foreach (Term term in terms)
        {
            Rational product = term.Coefficient;
            for (int i = 0; i < term.Monomial.VariableCount; i++)
            {
                int exponent = term.Monomial.ExponentOf(i);
                if (exponent > 0)
                {
                    if (i >= values.Count)
                    {
                        throw new ArgumentException($"No value was given for {DefaultName(i)}.", nameof(values));
                    }

                    for (int k = 0; k < exponent; k++)
                    {
                        product *= values[i];
                    }
                }
            }

            total += product;
        }

        return total;
    }

    public bool Equals(Poly? other)
    {
        if (other is null || other.terms.Length != terms.Length)
        {
            return false;
        }

        for (int i = 0; i < terms.Length; i++)
        {
            if (terms[i].Monomial != other.terms[i].Monomial || terms[i].Coefficient != other.terms[i].Coefficient)
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is Poly other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (Term term in terms)
        {
            hash.Add(term.Monomial);
            hash.Add(term.Coefficient);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => Write(DefaultName);

    public string Write(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return Write(i => i < names.Count ? names[i] : DefaultName(i));
    }

    public string Write(Func<int, string> name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (IsZero)
        {
            return "0";
        }

        var text = new StringBuilder();
        foreach (Term term in terms)
        {
            Rational magnitude = term.Coefficient.Abs();
            if (text.Length == 0)
            {
                text.Append(term.Coefficient.Sign < 0 ? "-" : string.Empty);
            }
            else
            {
                text.Append(term.Coefficient.Sign < 0 ? " - " : " + ");
            }

            if (term.Monomial.IsOne)
            {
                text.Append(magnitude.ToString());
            }
            else if (magnitude == Rational.One)
            {
                text.Append(term.Monomial.Write(name));
            }
            else
            {
                text.Append(magnitude.ToString()).Append('*').Append(term.Monomial.Write(name));
            }
        }

        return text.ToString();
    }

    private static void Accumulate(SortedDictionary<Monomial, Rational> sum, Monomial monomial, Rational coefficient)
    {
        ArgumentNullException.ThrowIfNull(monomial);
        ArgumentNullException.ThrowIfNull(coefficient);
        if (coefficient.IsZero)
        {
            return;
        }

        sum[monomial] = sum.TryGetValue(monomial, out Rational? old) ? old + coefficient : coefficient;
    }

    private static Poly Collect(SortedDictionary<Monomial, Rational> sum)
    {
        var result = new List<Term>(sum.Count);
        foreach (KeyValuePair<Monomial, Rational> entry in sum.Reverse())
        {
            if (!entry.Value.IsZero)
            {
                result.Add(new Term(entry.Key, entry.Value));
            }
        }

        return result.Count == 0 ? Zero : new Poly([.. result]);
    }

    private sealed class Reader(string text, IReadOnlyList<string> names)
    {
        private int position;

        public Poly ReadWhole()
        {
            Poly result = ReadSum();
            SkipSpaces();
            if (position < text.Length)
            {
                throw Problem($"unexpected '{text[position]}'");
            }

            return result;
        }

        private Poly ReadSum()
        {
            Poly result = ReadProduct();
            while (true)
            {
                SkipSpaces();
                if (Take('+'))
                {
                    result += ReadProduct();
                }
                else if (Take('-'))
                {
                    result -= ReadProduct();
                }
                else
                {
                    return result;
                }
            }
        }

        private Poly ReadProduct()
        {
            Poly result = ReadFactor();
            while (true)
            {
                SkipSpaces();
                if (Take('*'))
                {
                    result *= ReadFactor();
                }
                else if (Take('/'))
                {
                    Poly divisor = ReadFactor();
                    if (!divisor.IsConstant || divisor.IsZero)
                    {
                        throw Problem("only a non-zero number may follow '/'");
                    }

                    result = result.Scale(divisor.ConstantTerm.Inverse());
                }
                else
                {
                    return result;
                }
            }
        }

        private Poly ReadFactor()
        {
            SkipSpaces();
            if (Take('-'))
            {
                return -ReadFactor();
            }

            Poly result = ReadAtom();
            SkipSpaces();
            if (Take('^'))
            {
                SkipSpaces();
                int start = position;
                while (position < text.Length && char.IsAsciiDigit(text[position]))
                {
                    position++;
                }

                if (start == position)
                {
                    throw Problem("'^' needs a whole-number exponent");
                }

                result = result.Power(int.Parse(text.AsSpan(start, position - start), NumberStyles.None, CultureInfo.InvariantCulture));
            }

            return result;
        }

        private Poly ReadAtom()
        {
            SkipSpaces();
            if (Take('('))
            {
                Poly inner = ReadSum();
                SkipSpaces();
                if (!Take(')'))
                {
                    throw Problem("missing ')'");
                }

                return inner;
            }

            int start = position;
            if (position < text.Length && char.IsAsciiDigit(text[position]))
            {
                while (position < text.Length && char.IsAsciiDigit(text[position]))
                {
                    position++;
                }

                return Constant(Rational.FromInteger(BigInteger.Parse(text.AsSpan(start, position - start), NumberStyles.None, CultureInfo.InvariantCulture)));
            }

            while (position < text.Length && (char.IsAsciiLetterOrDigit(text[position]) || text[position] == '_'))
            {
                position++;
            }

            if (start == position)
            {
                throw Problem(position < text.Length ? $"unexpected '{text[position]}'" : "unexpected end");
            }

            string name = text[start..position];
            for (int i = 0; i < names.Count; i++)
            {
                if (string.Equals(names[i], name, StringComparison.Ordinal))
                {
                    return Variable(i);
                }
            }

            throw Problem($"unknown name '{name}'");
        }

        private bool Take(char c)
        {
            if (position < text.Length && text[position] == c)
            {
                position++;
                return true;
            }

            return false;
        }

        private void SkipSpaces()
        {
            while (position < text.Length && text[position] == ' ')
            {
                position++;
            }
        }

        private FormatException Problem(string what) =>
            new($"'{text}' is not a polynomial: {what} at character {(position + 1).ToString(CultureInfo.InvariantCulture)}.");
    }
}
