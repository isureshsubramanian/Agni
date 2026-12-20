using System.Numerics;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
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
        return new IntSym(TextHeads.Compared(first.Code, second.Code));
    }
}
