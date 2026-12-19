using System.Numerics;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private readonly Dictionary<string, Term> textComparisons = new(StringComparer.Ordinal);

    private Sym CompareTexts(List<Sym> values, PathState path)
    {
        if (values is not [Sym first, Sym second])
        {
            return Limited(Limits.DecimalsAndText, CoreType.IntType, "compare", path);
        }

        if (string.Equals(first.Key, second.Key, StringComparison.Ordinal))
        {
            return new IntSym(Term.Number(BigInteger.Zero));
        }

        string key = first.Key + " " + second.Key;
        if (textComparisons.TryGetValue(key, out Term? known))
        {
            path.Assume(Ranges.Within(known, BigInteger.MinusOne, BigInteger.One));
            return new IntSym(known);
        }

        if (textComparisons.TryGetValue(second.Key + " " + first.Key, out Term? reversed))
        {
            path.Assume(Ranges.Within(reversed, BigInteger.MinusOne, BigInteger.One));
            return new IntSym(Term.Subtract(Term.Number(BigInteger.Zero), reversed));
        }

        Sym made = Limited(Limits.DecimalsAndText, CoreType.IntType, "compare", path);
        if (made is not IntSym number)
        {
            return made;
        }

        textComparisons.Add(key, number.Term);
        path.Assume(Ranges.Within(number.Term, BigInteger.MinusOne, BigInteger.One));
        return number;
    }
}
