using System.Numerics;

namespace Agni.Kernel.Second;

internal sealed class PolynomialWork
{
    private const int Limit = 10_000_000;
    private long used;

    internal void Charge(long units)
    {
        used += units;
        Reader.Require(used <= Limit, "Polynomial work limit exceeded.");
    }
}

internal static class Evaluation
{
    internal const int MaxBits = 13_000;
    private const int MaxCases = 65_536;
    private static readonly BigInteger SignedLimit = BigInteger.One << 63;
    private static readonly BigInteger Wrap = BigInteger.One << 64;

    internal static bool ClosedTerm(Node term, Node result, PolynomialWork work)
    {
        if (result.Kind != "=" || result.Children[1].Kind != "integer" || !Node.Identical(term, result.Children[0]))
        {
            return false;
        }
        Dictionary<string, BigInteger> values = new(StringComparer.Ordinal);
        work.Charge(CountNodes(term, values));
        return TermValue(term, values) == result.Children[1].Value;
    }

    internal static bool Cases(List<Node> facts, Node result, PolynomialWork work)
    {
        var ranges = new (string Name, BigInteger Low, BigInteger High)[facts.Count / 2];
        Dictionary<string, BigInteger> values = new(StringComparer.Ordinal);
        BigInteger combinations = BigInteger.One;
        for (int i = 0; i < ranges.Length; i++)
        {
            var (term, low, high) = ArithmeticFacts.Bounds(facts[2 * i], facts[2 * i + 1]);
            Reader.Require(term.Kind == "name" && values.TryAdd(term.Name, low), "Invalid cases variable.");
            Reader.Require(high >= low, "Empty cases range.");
            combinations *= high - low + 1;
            Reader.Require(combinations <= MaxCases, "Too many cases.");
            ranges[i] = (term.Name, low, high);
        }
        work.Charge((long)combinations * CountNodes(result, values));
        return CheckRange(0);

        bool CheckRange(int index)
        {
            if (index == ranges.Length)
            {
                return FormulaValue(result, values);
            }
            var (name, low, high) = ranges[index];
            for (BigInteger value = low; value <= high; value++)
            {
                values[name] = value;
                if (!CheckRange(index + 1))
                {
                    return false;
                }
            }
            return true;
        }
    }

    private static int CountNodes(Node root, Dictionary<string, BigInteger> values)
    {
        Stack<Node> pending = new();
        pending.Push(root);
        int count = 0;
        while (pending.TryPop(out Node? node))
        {
            bool evaluable = node.Kind switch
            {
                "name" => node.Term && values.ContainsKey(node.Name),
                "integer" or "+" or "-" or "*" or "/" or "%" or "band" or "bor" or "bxor" or "shl" or "shr" => true,
                "true" or "false" or "not" or "and" or "or" or "implies" or "=" or "<=" or "<" => true,
                _ => Reader.Version5Arity(node.Kind) != 0,
            };
            Reader.Require(evaluable, "Expression is not evaluable.");
            count++;
            foreach (Node child in node.Children)
            {
                pending.Push(child);
            }
        }
        return count;
    }

    private static bool FormulaValue(Node formula, Dictionary<string, BigInteger> values, int depth = 0)
    {
        Reader.Require(depth <= Reader.MaxDepth, "Evaluation exceeds nesting limit.");
        return formula.Kind switch
        {
            "true" => true,
            "false" => false,
            "not" => !FormulaValue(formula.Children[0], values, depth + 1),
            "and" => FormulaValue(formula.Children[0], values, depth + 1) && FormulaValue(formula.Children[1], values, depth + 1),
            "or" => FormulaValue(formula.Children[0], values, depth + 1) || FormulaValue(formula.Children[1], values, depth + 1),
            "implies" => !FormulaValue(formula.Children[0], values, depth + 1) || FormulaValue(formula.Children[1], values, depth + 1),
            "=" => TermValue(formula.Children[0], values, depth + 1) == TermValue(formula.Children[1], values, depth + 1),
            "<=" => TermValue(formula.Children[0], values, depth + 1) <= TermValue(formula.Children[1], values, depth + 1),
            "<" => TermValue(formula.Children[0], values, depth + 1) < TermValue(formula.Children[1], values, depth + 1),
            _ => throw new InvalidProofException("Formula is not evaluable."),
        };

    }

    private static BigInteger TermValue(Node term, Dictionary<string, BigInteger> values, int depth = 0)
    {
        Reader.Require(depth <= Reader.MaxDepth, "Evaluation exceeds nesting limit.");
        if (term.Kind == "integer")
        {
            return term.Value;
        }
        if (term.Kind == "name")
        {
            return values[term.Name];
        }
        BigInteger left = TermValue(term.Children[0], values, depth + 1);
        BigInteger right = term.Children.Length >= 2 ? TermValue(term.Children[1], values, depth + 1) : BigInteger.Zero;
        BigInteger value = term.Kind switch
        {
            "+" => left + right,
            "-" => left - right,
            "*" => left * right,
            "/" when !right.IsZero => left / right,
            "%" when !right.IsZero => left % right,
            "band" => left & right,
            "bor" => left | right,
            "bxor" => left ^ right,
            "shr" when right >= 0 && right <= 63 => left >> (int)right,
            "shl" when right >= 0 && right <= 63 => (((left << (int)right) + SignedLimit) & (Wrap - 1)) - SignedLimit,
            "fadd" or "fsub" or "fmul" or "fdiv" or "frem" or "ffrom" or "fto" or "fval" =>
                DecimalValues.Evaluate(term.Kind, left, right),
            "tlen" or "tat" or "tcat" or "tone" or "tcmp" => TextValues.Evaluate(term.Kind, left, right, BigInteger.Zero),
            "tsub" => TextValues.Evaluate(term.Kind, left, right, TermValue(term.Children[2], values, depth + 1)),
            _ => throw new InvalidProofException("Undefined arithmetic operation."),
        };
        Reader.Require(BigInteger.Abs(value).GetBitLength() <= MaxBits, "Evaluation exceeds size limit.");
        return value;
    }
}
