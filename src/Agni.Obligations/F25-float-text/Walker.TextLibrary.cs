using System.Numerics;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private Sym TextLibrary(CorePrimitive primitive, List<Sym> values, PathState path, bool promise)
    {
        path.Note(Limits.DecimalsAndText);
        if (values is not [TextSym text, ..])
        {
            return TextLibraryUnknown(primitive, values, path, promise);
        }

        Term length = TextHeads.LengthOf(text.Code);
        switch (primitive.Operation, values)
        {
            case (CoreOperation.TextLength, _):
                if (!Proving(path))
                {
                    path.Assume(Ranges.Int(length));
                }

                return new IntSym(length);
            case (CoreOperation.TextPart, [_, IntSym from, IntSym to, ..]):
                TextGuard(primitive, Formula.AllOf([Formula.AtMost(Zero, from.Term), Formula.AtMost(from.Term, to.Term), Formula.AtMost(to.Term, length)]), [from.Term, to.Term], path, promise);
                return new TextSym(TextHeads.PartOf(text.Code, from.Term, to.Term));
            case (CoreOperation.TextAt, [_, IntSym index, ..]):
                TextGuard(primitive, Formula.Both(Formula.AtMost(Zero, index.Term), Formula.Below(index.Term, length)), [index.Term], path, promise);
                return new TextSym(TextHeads.PartOf(text.Code, index.Term, Term.Add(index.Term, Term.Number(BigInteger.One))));
            case (CoreOperation.TextStartsWith, [_, TextSym prefix]):
            {
                Term size = TextHeads.LengthOf(prefix.Code);
                return new BoolSym(Formula.Both(
                    Formula.AtMost(size, length),
                    Formula.Equal(TextHeads.PartOf(text.Code, Zero, size), prefix.Code)));
            }

            case (CoreOperation.TextEndsWith, [_, TextSym suffix]):
            {
                Term size = TextHeads.LengthOf(suffix.Code);
                return new BoolSym(Formula.Both(
                    Formula.AtMost(size, length),
                    Formula.Equal(TextHeads.PartOf(text.Code, Term.Subtract(length, size), length), suffix.Code)));
            }

            case (CoreOperation.TextContains, [_, TextSym part]):
            {
                Term size = TextHeads.LengthOf(part.Code);
                Term k = Term.Name(names.Fresh("k"));
                Term end = Term.Add(k, size);
                return new BoolSym(Formula.Exists(
                    k.Text,
                    Formula.Both(
                        Formula.AtMost(Zero, k),
                        Formula.Both(Formula.AtMost(end, length), Formula.Equal(TextHeads.PartOf(text.Code, k, end), part.Code)))));
            }

            default:
                return TextLibraryUnknown(primitive, values, path, promise);
        }
    }

    private Sym TextLibraryUnknown(CorePrimitive primitive, List<Sym> values, PathState path, bool promise)
    {
        if (primitive.Operation is CoreOperation.TextPart or CoreOperation.TextAt)
        {
            Term length = Term.Name(names.Fresh("tlen"));
            (Formula inside, Term[] indexes) = (primitive.Operation, values) switch
            {
                (CoreOperation.TextAt, [_, IntSym index, ..]) => (Formula.Both(Formula.AtMost(Zero, index.Term), Formula.Below(index.Term, length)), [index.Term]),
                (CoreOperation.TextPart, [_, IntSym from, IntSym to, ..]) => (Formula.AllOf([Formula.AtMost(Zero, from.Term), Formula.AtMost(from.Term, to.Term), Formula.AtMost(to.Term, length)]), new[] { from.Term, to.Term }),
                _ => (Formula.False, Array.Empty<Term>()),
            };
            TextGuard(primitive, inside, indexes, path, promise);
        }

        return Limited(Limits.DecimalsAndText, primitive.Type, "value", path);
    }

    private void TextGuard(CorePrimitive primitive, Formula inside, Term[] indexes, PathState path, bool promise)
    {
        if (ShownInProof(primitive, inside, path, promise, Limits.PlaceInProof))
        {
            return;
        }

        if (promise || primitive.Span.Length == 0)
        {
            Guard(inside, path, promise);
            return;
        }

        string limit = LimitOf(indexes, path, division: false) ?? Limits.TextInRange;
        Found.Add(new Obligation(function.Name, ObligationKind.TextInRange, null, primitive, primitive.Span, inside, path.Facts, limit));
        path.Assume(inside);
    }
}
