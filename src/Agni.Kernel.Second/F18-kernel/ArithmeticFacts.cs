using System.Numerics;
using static Agni.Kernel.Second.Node;

namespace Agni.Kernel.Second;

internal static class ArithmeticFacts
{
    private static readonly Node Zero = Integer(0);
    private static readonly BigInteger SignedLimit = BigInteger.One << 63;

    internal static (Node Term, BigInteger Low, BigInteger High) Bounds(Node lower, Node upper)
    {
        Reader.Require(lower.Kind == "<=" && upper.Kind == "<=" &&
            lower.Children[0].Kind == "integer" && upper.Children[1].Kind == "integer" &&
            Identical(lower.Children[1], upper.Children[0]), "Invalid bounds.");
        return (lower.Children[1], lower.Children[0].Value, upper.Children[1].Value);
    }

    internal static Node ProductBounds(Node lowerA, Node upperA, Node lowerB, Node upperB, out Node product)
    {
        var a = Bounds(lowerA, upperA);
        var b = Bounds(lowerB, upperB);
        BigInteger[] corners = [a.Low * b.Low, a.Low * b.High, a.High * b.Low, a.High * b.High];
        product = Operation("*", a.Term, b.Term);
        return Make("and", Make("<=", Integer(corners.Min()), product), Make("<=", product, Integer(corners.Max())));
    }

    internal static bool QuotientBounds(Node divisorBound, Node dividendSign, Node result)
    {
        if (divisorBound.Kind != "<=" || !Identical(divisorBound.Children[0], Integer(1)) || dividendSign.Kind != "<=")
        {
            return false;
        }

        Node divisor = divisorBound.Children[1];
        Node lower = dividendSign.Children[0];
        Node upper = dividendSign.Children[1];
        if (Identical(lower, Zero))
        {
            Node quotient = Operation("/", upper, divisor);
            return Identical(result, Make("and", Make("<=", Zero, quotient), Make("<=", quotient, upper)));
        }

        if (Identical(upper, Zero))
        {
            Node quotient = Operation("/", lower, divisor);
            return Identical(result, Make("and", Make("<=", lower, quotient), Make("<=", quotient, Zero)));
        }

        return false;
    }

    internal static Node ProductSign(Node a, Node b)
    {
        Reader.Require(Nonnegative(a) && Nonnegative(b), "Invalid product sign premises.");
        string comparison = a.Kind == "<" && b.Kind == "<" ? "<" : "<=";
        return Make(comparison, Zero, Operation("*", a.Children[1], b.Children[1]));
    }

    private static bool Nonnegative(Node premise) =>
        premise.Kind is "<" or "<=" && Identical(premise.Children[0], Zero);

    internal static Node Square(Node term) => Make("<=", Zero, Operation("*", term, term));

    internal static Node TermDivision(Node nonzero, Node a)
    {
        Reader.Require(nonzero.Kind == "not" && nonzero.Children[0].Kind == "=" &&
            Identical(nonzero.Children[0].Children[1], Zero), "Invalid nonzero premise.");
        Node b = nonzero.Children[0].Children[0];
        Node q = Operation("/", a, b);
        Node r = Operation("%", a, b);
        Node negative = Operation("-", Zero, b);
        return Conjoin(
            Make("=", a, Operation("+", Operation("*", b, q), r)),
            Make("implies", Make("<=", Zero, a), Make("<=", Zero, r)),
            Make("implies", Make("<=", a, Zero), Make("<=", r, Zero)),
            Make("implies", Make("<", Zero, b), Make("and", Make("<", r, b), Make("<", negative, r))),
            Make("implies", Make("<", b, Zero), Make("and", Make("<", b, r), Make("<", r, negative))));
    }

    internal static Node Bits(Node a, Node b, int width)
    {
        BigInteger power = BigInteger.One << width;
        Node limit = Integer(power);
        Node mask = Integer(power - 1);
        Node and = Operation("band", a, b);
        Node or = Operation("bor", a, b);
        Node xor = Operation("bxor", a, b);
        Node aNonnegative = Make("<=", Zero, a);
        Node bNonnegative = Make("<=", Zero, b);
        Node andNonnegative = Make("<=", Zero, and);
        return Conjoin(
            Make("=", Operation("+", a, b), Operation("+", xor, Operation("*", Integer(2), and))),
            Make("=", or, Operation("+", xor, and)),
            Make("implies", aNonnegative, Make("and", andNonnegative, Make("<=", and, a))),
            Make("implies", bNonnegative, Make("and", andNonnegative, Make("<=", and, b))),
            Make("implies", Make("and", aNonnegative, bNonnegative), Make("<=", Zero, xor)),
            Make("implies", Make("and", Make("<", a, Zero), Make("<", b, Zero)), Make("<", and, Zero)),
            Make("implies", Conjoin(aNonnegative, Make("<", a, limit), bNonnegative, Make("<", b, limit)),
                Make("and", Make("<", or, limit), Make("<", xor, limit))),
            Make("implies", Conjoin(Make("=", Operation("band", a, mask), Zero), bNonnegative, Make("<=", b, mask)),
                Make("=", and, Zero)));
    }

    internal static Node Mask(Node a, int width)
    {
        BigInteger power = BigInteger.One << width;
        Node mask = Integer(power - 1);
        Node low = Operation("band", a, mask);
        Node high = Operation("shr", a, Integer(width));
        return Conjoin(
            Make("=", a, Operation("+", Operation("*", Integer(power), high), low)),
            Make("<=", Zero, low),
            Make("<=", low, mask),
            Make("=", Operation("band", a, Integer(-power)), Operation("-", a, low)));
    }

    internal static Node Field(Node a, int start, int end)
    {
        BigInteger lowerPower = BigInteger.One << start;
        BigInteger upperPower = BigInteger.One << end;
        return Make("=", Operation("band", a, Integer(upperPower - lowerPower)),
            Operation("-", Operation("band", a, Integer(upperPower - 1)), Operation("band", a, Integer(lowerPower - 1))));
    }

    internal static Node Shift(Node a, int count)
    {
        BigInteger safeLimit = SignedLimit >> count;
        Node shift = Operation("shl", a, Integer(count));
        return Make("and",
            Make("implies", Make("and", Make("<=", Integer(-safeLimit), a), Make("<=", a, Integer(safeLimit - 1))),
                Make("=", shift, Operation("*", Integer(BigInteger.One << count), a))),
            Make("and", Make("<=", Integer(-SignedLimit), shift), Make("<=", shift, Integer(SignedLimit - 1))));
    }

    private static Node Conjoin(params Node[] formulas)
    {
        Node tail = formulas[^1];
        for (int i = formulas.Length - 2; i >= 0; i--)
        {
            tail = Make("and", formulas[i], tail);
        }
        return tail;
    }
}
