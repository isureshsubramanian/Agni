using System.Numerics;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private readonly HashSet<string> textComparisons = new(StringComparer.Ordinal);

    private Sym CompareTexts(List<Sym> values, PathState path)
    {
        if (values is not [TextSym first, TextSym second])
        {
            return Limited(Limits.DecimalsAndText, CoreType.IntType, "compare", path);
        }

        if (first.Code.Equals(second.Code))
        {
            return new IntSym(Term.Number(BigInteger.Zero));
        }

        path.Note(Limits.DecimalsAndText);
        Term compared = TextHeads.Compared(first.Code, second.Code);
        path.Assume(Ranges.Within(compared, BigInteger.MinusOne, BigInteger.One));
        textComparisons.Add(compared.Text);
        Term reversed = TextHeads.Compared(second.Code, first.Code);
        if (textComparisons.Contains(reversed.Text))
        {
            path.Assume(Formula.Equal(compared, Term.Subtract(Term.Number(BigInteger.Zero), reversed)));
        }

        return new IntSym(compared);
    }
}
