using System.Numerics;

namespace Agni.Kernel;

internal static class TextCoding
{
    public static readonly BigInteger Points = 1_114_112;

    public static bool Handles(string head) => head is "tlen" or "tat" or "tcat" or "tsub" or "tone" or "tcmp";

    public static BigInteger Value(string head, IReadOnlyList<BigInteger> args) =>
        head switch
        {
            "tlen" => Decode(args[0]).Count,
            "tat" => At(Decode(args[0]), args[1]),
            "tcat" => Encode([.. Decode(args[0]), .. Decode(args[1])]),
            "tsub" => Part(Decode(args[0]), args[1], args[2]),
            "tone" => args[0].Sign >= 0 && args[0] < Points ? args[0] + 1 : BigInteger.Zero,
            _ => Compare(Decode(args[0]), Decode(args[1])),
        };

    public static List<BigInteger> Decode(BigInteger code)
    {
        var points = new List<BigInteger>();
        while (code.Sign > 0)
        {
            BigInteger digit = BigInteger.Remainder(code, Points);
            if (digit.IsZero)
            {
                digit = Points;
            }

            points.Add(digit - 1);
            code = (code - digit) / Points;
        }

        return points;
    }

    public static BigInteger Encode(IReadOnlyList<BigInteger> points)
    {
        BigInteger code = BigInteger.Zero;
        for (int j = points.Count - 1; j >= 0; j--)
        {
            code = (code * Points) + points[j] + 1;
        }

        return code;
    }

    private static BigInteger At(List<BigInteger> points, BigInteger i) =>
        i.Sign >= 0 && i < points.Count ? points[(int)i] : BigInteger.MinusOne;

    private static BigInteger Part(List<BigInteger> points, BigInteger from, BigInteger upTo)
    {
        int start = from.Sign <= 0 ? 0 : from >= points.Count ? points.Count : (int)from;
        int end = upTo >= points.Count ? points.Count : upTo.Sign <= 0 ? 0 : (int)upTo;
        return start < end ? Encode(points.GetRange(start, end - start)) : BigInteger.Zero;
    }

    private static BigInteger Compare(List<BigInteger> a, List<BigInteger> b)
    {
        for (int i = 0; i < a.Count && i < b.Count; i++)
        {
            if (a[i] != b[i])
            {
                return a[i] < b[i] ? BigInteger.MinusOne : BigInteger.One;
            }
        }

        return a.Count.CompareTo(b.Count);
    }
}
