using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private Sym TextLibrary(CorePrimitive primitive, List<Sym> values, PathState path, bool promise)
    {
        if (primitive.Operation is CoreOperation.TextPart or CoreOperation.TextAt)
        {
            Term length = Term.Name(names.Fresh("tlen"));
            Formula inside = (primitive.Operation, values) switch
            {
                (CoreOperation.TextAt, [_, IntSym index, ..]) => Formula.Both(Formula.AtMost(Zero, index.Term), Formula.Below(index.Term, length)),
                (CoreOperation.TextPart, [_, IntSym from, IntSym to, ..]) => Formula.AllOf([Formula.AtMost(Zero, from.Term), Formula.AtMost(from.Term, to.Term), Formula.AtMost(to.Term, length)]),
                _ => Formula.False,
            };
            Guard(inside, path, promise);
        }

        return Limited(Limits.DecimalsAndText, primitive.Type, "value", path);
    }
}
