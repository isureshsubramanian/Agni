using System.Numerics;

namespace Agni.Kernel.Second;

internal sealed class Linear
{
    private sealed class AtomComparer : IEqualityComparer<Node>
    {
        public bool Equals(Node? x, Node? y) => x is null ? y is null : y is not null && Node.Identical(x, y);
        public int GetHashCode(Node obj)
        {
            HashCode hash = new();
            Stack<Node> pending = new();
            pending.Push(obj);
            while (pending.TryPop(out Node? node))
            {
                hash.Add(node.Kind, StringComparer.Ordinal);
                hash.Add(node.Name, StringComparer.Ordinal);
                hash.Add(node.Value);
                hash.Add(node.Children.Length);
                foreach (Node child in node.Children)
                {
                    pending.Push(child);
                }
            }
            return hash.ToHashCode();
        }
    }

    private readonly Dictionary<Node, BigInteger> coefficients = new(new AtomComparer());
    private BigInteger constant;

    private static void CheckSize(BigInteger value) =>
        Reader.Require(BigInteger.Abs(value).GetBitLength() <= 13000, "Linear arithmetic exceeds size limit.");

    private void CheckSize()
    {
        CheckSize(constant);
        foreach (BigInteger value in coefficients.Values)
        {
            CheckSize(value);
        }
    }

    private void Add(Linear other, BigInteger factor, bool checkProducts)
    {
        BigInteger product = other.constant * factor;
        if (checkProducts)
        {
            CheckSize(product);
        }
        constant += product;
        foreach (var item in other.coefficients)
        {
            product = item.Value * factor;
            if (checkProducts)
            {
                CheckSize(product);
            }
            BigInteger value = coefficients.GetValueOrDefault(item.Key) + product;
            if (value.IsZero)
            {
                coefficients.Remove(item.Key);
            }
            else
            {
                coefficients[item.Key] = value;
            }
        }
    }

    private static Linear Normalize(Node term)
    {
        Stack<(Node Node, bool Finish)> pending = new();
        Stack<Linear> values = new();
        pending.Push((term, false));
        while (pending.TryPop(out var item))
        {
            Node node = item.Node;
            Linear value;
            if (node.Kind is "+" or "-" or "*")
            {
                if (!item.Finish)
                {
                    pending.Push((node, true));
                    pending.Push((node.Children[1], false));
                    pending.Push((node.Children[0], false));
                    continue;
                }
                Linear right = values.Pop();
                Linear left = values.Pop();
                value = new Linear();
                if (node.Kind == "*")
                {
                    Reader.Require(left.coefficients.Count == 0 || right.coefficients.Count == 0, "Nonlinear product.");
                    if (left.coefficients.Count == 0)
                    {
                        value.Add(right, left.constant, false);
                    }
                    else
                    {
                        value.Add(left, right.constant, false);
                    }
                }
                else
                {
                    value.Add(left, BigInteger.One, false);
                    value.Add(right, node.Kind == "+" ? BigInteger.One : BigInteger.MinusOne, false);
                }
            }
            else
            {
                value = new Linear();
                if (node.Kind == "integer")
                {
                    value.constant = node.Value;
                }
                else
                {
                    value.coefficients.Add(node, BigInteger.One);
                }
            }
            value.CheckSize();
            values.Push(value);
        }
        return values.Pop();
    }

    private static (Linear Value, bool Equality) Literal(Node formula)
    {
        bool negated = formula.Kind == "not";
        Node comparison = negated ? formula.Children[0] : formula;
        Reader.Require(comparison.Kind is "<=" or "<" || (!negated && comparison.Kind == "="), "Not a linear literal.");
        Linear left = Normalize(comparison.Children[0]);
        Linear right = Normalize(comparison.Children[1]);
        Linear value = new();
        value.Add(negated ? right : left, BigInteger.One, false);
        value.Add(negated ? left : right, BigInteger.MinusOne, false);
        if (negated ? comparison.Kind == "<=" : comparison.Kind == "<")
        {
            value.constant += BigInteger.One;
        }
        value.CheckSize();
        return (value, comparison.Kind == "=");
    }

    internal static bool Verify(List<(Node Premise, BigInteger Factor)> premises, Node result, ref BigInteger work)
    {
        List<(Linear Value, BigInteger Factor)> normalized = [];
        foreach (var pair in premises)
        {
            var literal = Literal(pair.Premise);
            Reader.Require(!pair.Factor.IsZero && (literal.Equality || pair.Factor.Sign > 0), "Invalid linear factor.");
            work += BigInteger.One + literal.Value.coefficients.Count;
            Reader.Require(work <= 200_000, "Linear work limit exceeded.");
            normalized.Add((literal.Value, pair.Factor));
        }
        Linear sum = new();
        foreach (var pair in normalized)
        {
            sum.Add(pair.Value, pair.Factor, true);
        }
        sum.CheckSize();
        if (result.Kind == "false")
        {
            return sum.coefficients.Count == 0 && sum.constant.Sign > 0;
        }
        var conclusion = Literal(result);
        if (conclusion.Equality || conclusion.Value.coefficients.Count != sum.coefficients.Count)
        {
            return false;
        }
        BigInteger divisor = BigInteger.Zero;
        foreach (BigInteger coefficient in sum.coefficients.Values)
        {
            divisor = BigInteger.GreatestCommonDivisor(divisor, BigInteger.Abs(coefficient));
        }
        if (divisor.IsZero)
        {
            divisor = BigInteger.One;
        }
        foreach (var coefficient in sum.coefficients)
        {
            if (!conclusion.Value.coefficients.TryGetValue(coefficient.Key, out BigInteger actual) || actual != coefficient.Value / divisor)
            {
                return false;
            }
        }
        BigInteger ceiling = BigInteger.DivRem(sum.constant, divisor, out BigInteger remainder);
        if (remainder.Sign > 0)
        {
            ceiling += BigInteger.One;
        }
        return conclusion.Value.constant <= ceiling;
    }
}
