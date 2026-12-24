using System.Numerics;
using Agni.Core;
using Agni.Prover;
using Agni.Semantics;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private Sym TextFunction(CorePrimitive primitive, List<Sym> values, PathState path, bool promise)
    {
        path.Note(Limits.DecimalsAndText);
        bool looks = primitive.Operation is CoreOperation.TextSplit or CoreOperation.TextReplace;
        if (looks)
        {
            TextToFindGuard(primitive, values[1], path, promise);
        }

        List<Sym> operands = looks ? values[..^1] : values;
        string key = CallKey("$" + primitive.Operation, operands);
        if (path.Memo.TryGetValue(key, out Sym? earlier))
        {
            return earlier;
        }

        Sym result = Fresh(primitive.Type, "text_" + primitive.Operation.ToString()[4..].ToLowerInvariant(), path, 0);
        TextFunctionFacts(primitive.Operation, operands, result, path);
        path.Memo = path.Memo.SetItem(key, result);
        return result;
    }

    private static void TextFunctionFacts(CoreOperation operation, List<Sym> operands, Sym result, PathState path)
    {
        if (operands is not [TextSym text, ..])
        {
            return;
        }

        Term length = TextHeads.LengthOf(text.Code);
        switch (operation, result)
        {
            case (CoreOperation.TextTrim, TextSym trimmed):
                path.Assume(Formula.AtMost(TextHeads.LengthOf(trimmed.Code), length));
                break;
            case (CoreOperation.TextToUpper or CoreOperation.TextToLower, TextSym changed):
                path.Assume(Formula.Equal(TextHeads.LengthOf(changed.Code), length));
                break;
            case (CoreOperation.TextSplit, ListSym pieces):
                path.Assume(Formula.AtMost(Term.Number(BigInteger.One), pieces.Length));
                break;
            case (CoreOperation.TextFind, DataSym found) when operands is [_, TextSym part]
                && found.Type.FindCase(BuiltInTypes.Some) is { } some && found.Fields[some.Index] is [IntSym place]:
                path.Assume(Formula.IfThen(
                    Formula.Equal(found.Tag, Term.Number(some.Index)),
                    Formula.Both(
                        Formula.AtMost(Zero, place.Term),
                        Formula.AtMost(Term.Add(place.Term, TextHeads.LengthOf(part.Code)), length))));
                break;
            default:
                break;
        }
    }

    private void TextToFindGuard(CorePrimitive primitive, Sym part, PathState path, bool promise)
    {
        if (part is TextSym { Literal.Length: > 0 })
        {
            return;
        }

        Formula present = part is TextSym text ? Formula.Below(Zero, text.Code) : Formula.Name(names.Fresh("p_present"));
        if (ShownInProof(primitive, present, path, promise, Limits.FindInProof))
        {
            return;
        }

        if (promise || primitive.Span.Length == 0)
        {
            Guard(present, path, promise);
            return;
        }

        Found.Add(new Obligation(function.Name, ObligationKind.TextInRange, null, primitive, primitive.Span, present, path.Facts, Limits.TextToFind));
        path.Assume(present);
    }
}
