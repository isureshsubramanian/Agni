using System.Numerics;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private void DivisorNotZero(CorePrimitive primitive, Term divisor, PathState path)
    {
        if (divisor.IsNumber && !divisor.Value.IsZero)
        {
            return;
        }

        Formula goal = Formula.Negate(Formula.Equal(divisor, Term.Number(BigInteger.Zero)));
        Found.Add(new Obligation(function.Name, ObligationKind.DivisorNotZero, null, primitive, primitive.Span, goal, path.Facts, OtherLimit(path) ?? Limits.DivisorMayBeZero));
        path.Assume(goal);
    }

    private void Division(CorePrimitive primitive, List<Sym> values, Term value, PathState path)
    {
        Term dividend = AsTerm(values[0], path);
        Term divisor = AsTerm(values[1], path);
        DivisorNotZero(primitive, divisor, path);
        if (divisor.IsNumber)
        {
            Overflow(primitive, value, path);
            return;
        }

        Formula goal = Formula.Either(
            Formula.Negate(Formula.Equal(dividend, Term.Number(Ranges.Smallest))),
            Formula.Negate(Formula.Equal(divisor, Term.Number(BigInteger.MinusOne))));
        Found.Add(new Obligation(function.Name, ObligationKind.Overflow, null, primitive, primitive.Span, goal, path.Facts, OtherLimit(path) ?? Limits.DivisionOverflow));
        path.Assume(goal);
        path.Assume(Ranges.Int(value));
    }

    private static string? OtherLimit(PathState path) =>
        path.Limits.FirstOrDefault(static l => !string.Equals(l, Limits.Division, StringComparison.Ordinal));
}
