using System.Numerics;

namespace Agni.Kernel.Second;

internal sealed class Polynomial(PolynomialWork work)
{
    private const int MaxDegree = 16;
    private const int MaxMonomials = 2000;
    private static readonly Monomial One = new([]);
    private readonly Dictionary<Node, int> atoms = new(new AtomComparer());

    private sealed class Monomial(int[] atoms) : IEquatable<Monomial>, IComparable<Monomial>
    {
        private readonly int[] ids = atoms;

        internal int Degree => ids.Length;

        public bool Equals(Monomial? other) => other is not null && ids.AsSpan().SequenceEqual(other.ids);

        public override bool Equals(object? obj) => obj is Monomial other && Equals(other);

        public override int GetHashCode()
        {
            HashCode hash = new();
            foreach (int id in ids)
            {
                hash.Add(id);
            }
            return hash.ToHashCode();
        }

        public int CompareTo(Monomial? other)
        {
            if (other is null)
            {
                return 1;
            }
            int byDegree = Degree.CompareTo(other.Degree);
            return byDegree == 0 ? ids.AsSpan().SequenceCompareTo(other.ids) : byDegree;
        }

        internal Monomial Multiply(Monomial other)
        {
            if (Degree == 0 || other.Degree == 0)
            {
                return Degree == 0 ? other : this;
            }
            int[] merged = new int[Degree + other.Degree];
            int i = 0;
            int j = 0;
            for (int k = 0; k < merged.Length; k++)
            {
                merged[k] = j == other.Degree || (i < Degree && ids[i] <= other.ids[j])
                    ? ids[i++]
                    : other.ids[j++];
            }
            return new Monomial(merged);
        }
    }

    private sealed class Form
    {
        internal Dictionary<Monomial, BigInteger> Coefficients { get; } = [];
        internal BigInteger Constant => Coefficients.GetValueOrDefault(One);
        internal int Size => 1 + Coefficients.Count - (Coefficients.ContainsKey(One) ? 1 : 0);

        internal void Add(Monomial monomial, BigInteger coefficient)
        {
            BigInteger total = Coefficients.GetValueOrDefault(monomial) + coefficient;
            if (total.IsZero)
            {
                Coefficients.Remove(monomial);
            }
            else
            {
                Coefficients[monomial] = total;
            }
        }

        internal void Add(Form source, bool subtract = false)
        {
            foreach (var (monomial, coefficient) in source.Coefficients)
            {
                Add(monomial, subtract ? -coefficient : coefficient);
            }
        }

        internal void Check()
        {
            Reader.Require(Coefficients.Count <= MaxMonomials, "Too many monomials.");
            foreach (var (monomial, coefficient) in Coefficients)
            {
                CheckCoefficient(monomial, coefficient);
            }
        }

        internal void AddFinished(Monomial monomial, BigInteger coefficient)
        {
            if (!coefficient.IsZero)
            {
                CheckCoefficient(monomial, coefficient);
                Reader.Require(Coefficients.Count < MaxMonomials, "Too many monomials.");
                Coefficients.Add(monomial, coefficient);
            }
        }

        private static void CheckCoefficient(Monomial monomial, BigInteger coefficient)
        {
            Reader.Require(monomial.Degree <= MaxDegree, "Polynomial degree exceeds limit.");
            Reader.Require(BigInteger.Abs(coefficient).GetBitLength() <= Evaluation.MaxBits, "Polynomial coefficient exceeds size limit.");
        }
    }

    internal bool Verify(List<(Node Premise, Node Factor)> premises, Node result)
    {
        Form sum = new();
        foreach (var (premise, factor) in premises)
        {
            var (literal, equality) = Literal(premise);
            Reader.Require(equality || (factor.Kind == "integer" && factor.Value.Sign > 0), "Invalid inequality factor.");
            Form multiplier = Normalize(factor);
            Reader.Require(multiplier.Coefficients.Count != 0, "Zero polynomial factor.");
            work.Charge(1 + (long)literal.Size * multiplier.Size);
            sum.Add(Multiply(literal, multiplier));
        }
        sum.Check();
        if (result.Kind == "false")
        {
            return sum.Size == 1 && sum.Constant.Sign > 0;
        }

        var (conclusion, isEquality) = Literal(result);
        if (isEquality || sum.Size != conclusion.Size)
        {
            return false;
        }
        BigInteger gcd = BigInteger.Zero;
        foreach (var (monomial, coefficient) in sum.Coefficients)
        {
            if (monomial.Degree != 0)
            {
                gcd = BigInteger.GreatestCommonDivisor(gcd, coefficient);
            }
        }
        if (gcd.IsZero)
        {
            gcd = BigInteger.One;
        }
        foreach (var (monomial, coefficient) in sum.Coefficients)
        {
            if (monomial.Degree != 0 && conclusion.Coefficients.GetValueOrDefault(monomial) != coefficient / gcd)
            {
                return false;
            }
        }
        BigInteger ceiling = BigInteger.DivRem(sum.Constant, gcd, out BigInteger remainder);
        return conclusion.Constant <= ceiling + (remainder.Sign > 0 ? 1 : 0);
    }

    private (Form Value, bool Equality) Literal(Node formula)
    {
        bool negated = formula.Kind == "not";
        Node comparison = negated ? formula.Children[0] : formula;
        Reader.Require(comparison.Kind is "<=" or "<" || (!negated && comparison.Kind == "="), "Not a polynomial literal.");
        Form value = Normalize(comparison.Children[negated ? 1 : 0]);
        value.Add(Normalize(comparison.Children[negated ? 0 : 1]), subtract: true);
        if (comparison.Kind == (negated ? "<=" : "<"))
        {
            value.Add(One, BigInteger.One);
        }
        value.Check();
        return (value, comparison.Kind == "=");
    }

    private Form Normalize(Node term, int depth = 0)
    {
        Reader.Require(depth <= Reader.MaxDepth, "Polynomial exceeds nesting limit.");
        Form result = new();
        switch (term.Kind)
        {
            case "+":
            case "-":
                result = Normalize(term.Children[0], depth + 1);
                result.Add(Normalize(term.Children[1], depth + 1), term.Kind == "-");
                break;
            case "*":
                Form left = Normalize(term.Children[0], depth + 1);
                Form right = Normalize(term.Children[1], depth + 1);
                work.Charge((long)left.Size * right.Size);
                return Multiply(left, right);
            case "integer":
                result.Add(One, term.Value);
                break;
            default:
                if (!atoms.TryGetValue(term, out int id))
                {
                    id = atoms.Count;
                    atoms.Add(term, id);
                }
                result.Add(new Monomial([id]), BigInteger.One);
                break;
        }
        result.Check();
        return result;
    }

    private static Form Multiply(Form left, Form right)
    {
        Form product = new();
        if (left.Coefficients.Count == 0 || right.Coefficients.Count == 0)
        {
            return product;
        }
        if (left.Coefficients.Count > right.Coefficients.Count)
        {
            (left, right) = (right, left);
        }
        var columns = right.Coefficients.OrderBy(entry => entry.Key).ToArray();
        var frontier = new PriorityQueue<(Monomial Row, BigInteger Coefficient, int Column), Monomial>();
        foreach (var (key, coefficient) in left.Coefficients)
        {
            frontier.Enqueue((key, coefficient, 0), key.Multiply(columns[0].Key));
        }
        while (frontier.TryPeek(out _, out Monomial? key))
        {
            BigInteger coefficient = BigInteger.Zero;
            while (frontier.TryPeek(out var cell, out Monomial? candidate) && key.Equals(candidate))
            {
                frontier.Dequeue();
                coefficient += cell.Coefficient * columns[cell.Column].Value;
                int next = cell.Column + 1;
                if (next < columns.Length)
                {
                    frontier.Enqueue((cell.Row, cell.Coefficient, next), cell.Row.Multiply(columns[next].Key));
                }
            }
            product.AddFinished(key, coefficient);
        }
        return product;
    }
}
