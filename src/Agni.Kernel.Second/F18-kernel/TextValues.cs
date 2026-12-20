using System.Numerics;

namespace Agni.Kernel.Second;

internal static class TextValues
{
    internal const int Base = 1114112;

    private static List<BigInteger> Decode(BigInteger code)
    {
        List<BigInteger> points = [];
        while (code.Sign > 0)
        {
            code = BigInteger.DivRem(code - 1, Base, out BigInteger point);
            points.Add(point);
        }
        return points;
    }

    internal static BigInteger Evaluate(string head, BigInteger left, BigInteger right, BigInteger end)
    {
        if (head == "tone")
        {
            return left >= 0 && left < Base ? left + 1 : BigInteger.Zero;
        }

        List<BigInteger> text = Decode(left);
        switch (head)
        {
            case "tlen":
                return text.Count;
            case "tat":
                return right >= 0 && right < text.Count ? text[(int)right] : BigInteger.MinusOne;
            case "tcat":
                return BigInteger.Max(left, 0) + BigInteger.Max(right, 0) * BigInteger.Pow(Base, text.Count);
            case "tsub":
                BigInteger start = BigInteger.Max(right, 0);
                BigInteger stop = BigInteger.Min(end, text.Count);
                BigInteger code = BigInteger.Zero;
                for (BigInteger index = stop; index > start; index--)
                {
                    code = code * Base + text[(int)index - 1] + 1;
                }
                return code;
            case "tcmp":
                List<BigInteger> other = Decode(right);
                int common = Math.Min(text.Count, other.Count);
                for (int index = 0; index < common; index++)
                {
                    int comparison = text[index].CompareTo(other[index]);
                    if (comparison != 0)
                    {
                        return Math.Sign(comparison);
                    }
                }
                return text.Count.CompareTo(other.Count);
            default:
                throw new InvalidProofException("Unknown text head.");
        }
    }
}
