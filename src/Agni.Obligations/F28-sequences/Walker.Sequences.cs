using Agni.Core;
using Agni.Diagnostics;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed record SequenceHasItem(TextSpan Span) : CoreExpression(CoreType.Bool, Span);

internal sealed record SequenceItem(CoreLocal Local, TextSpan Span) : CoreExpression(Local.Type, Span);

internal sealed partial class Walker
{
    private readonly Dictionary<CoreSequenceLoop, CoreLoop> sequenceLoops = new(ReferenceEqualityComparer.Instance);

    private Continuation EnterSequenceLoop(CoreSequenceLoop sequence, PathState path, Continuation next)
    {
        Eval(sequence.Source, null, path, promise: false);
        if (!sequenceLoops.TryGetValue(sequence, out CoreLoop? loop))
        {
            IReadOnlyList<CoreStatement> body = sequence.Item is { } item
                ? [new CoreSet(item, new SequenceItem(item, sequence.Span), sequence.Span), .. sequence.Body]
                : sequence.Body;
            loop = new CoreLoop(sequence.Id, sequence.Before, new SequenceHasItem(sequence.Span), body, [], sequence.Span)
            {
                Promises = sequence.Promises,
            };
            sequenceLoops.Add(sequence, loop);
        }

        return Mode.Bound > 0 ? Unroll(loop, next) : EnterLoop(loop, path, next);
    }

    private void IndexGuard(CorePrimitive primitive, Formula condition, Term[] indexes, PathState path, bool promise)
    {
        if (!function.IsSequence && primitive.Written && primitive.Span.Length > 0 && !promise && !Proving(path))
        {
            string limit = LimitOf(indexes, path, division: false) ?? Limits.ListInRange;
            Found.Add(new Obligation(function.Name, ObligationKind.ListInRange, null, primitive, primitive.Span, condition, path.Facts, limit));
        }

        if (function.IsSequence && !promise && !Proving(path))
        {
            Found.Add(new Obligation(function.Name, ObligationKind.ListInRange, null, primitive, primitive.Span,
                condition, path.Facts, path.Limits.FirstOrDefault() ?? Limits.ListInRange));
        }

        if (ChecksTwinSafety && !function.IsSequence && !promise && !Proving(path))
        {
            CheckTwinSafety(condition, path, primitive.Span);
        }

        if (!ShownInProof(primitive, condition, path, promise, Limits.PlaceInProof))
        {
            Guard(condition, path, promise);
        }
    }
}
