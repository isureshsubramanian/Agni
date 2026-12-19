using System.Numerics;
using System.Runtime.CompilerServices;
using Agni.Core;
using Agni.Kernel;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    public const string AndHead = "band";

    public const string OrHead = "bor";

    public const string XorHead = "bxor";

    public const string LeftHead = "shl";

    public const string RightHead = "shr";

    private const int LastCount = 63;

    private static readonly ConditionalWeakTable<CoreProgram, HashSet<CoreExpression>> MathsShiftsOf = new();

    private readonly Dictionary<string, string> bitLimits = new(StringComparer.Ordinal);

    public static bool IsBitHead(string head) => head is AndHead or OrHead or XorHead or LeftHead or RightHead;

    internal static IReadOnlySet<CoreExpression> MathsShifts(CoreProgram program) => MathsShiftsOf.GetValue(program, Collect);

    private IntSym Bits(CorePrimitive primitive, List<Sym> values, PathState path, bool promise)
    {
        Term left = AsTerm(values[0], path);
        switch (primitive.Operation)
        {
            case CoreOperation.BitNot:
                return new IntSym(Term.Subtract(Term.Number(BigInteger.MinusOne), left));
            case CoreOperation.BitAnd or CoreOperation.BitOr or CoreOperation.BitXor:
                return new IntSym(Logical(primitive.Operation, left, AsTerm(values[1], path), path));
            default:
                return new IntSym(Shift(primitive, left, AsTerm(values[1], path), path, promise));
        }
    }

    private Term Logical(CoreOperation operation, Term a, Term b, PathState path)
    {
        if (a.IsNumber && b.IsNumber)
        {
            return Term.Number(operation switch
            {
                CoreOperation.BitAnd => a.Value & b.Value,
                CoreOperation.BitOr => a.Value | b.Value,
                _ => a.Value ^ b.Value,
            });
        }

        if (a.IsNumber || (!b.IsNumber && string.CompareOrdinal(a.Text, b.Text) > 0))
        {
            (a, b) = (b, a);
        }

        if (b.IsNumber && Plain(operation, a, b.Value) is { } plain)
        {
            return plain;
        }

        string head = operation switch
        {
            CoreOperation.BitAnd => AndHead,
            CoreOperation.BitOr => OrHead,
            _ => XorHead,
        };
        string limit = operation == CoreOperation.BitAnd && b.IsNumber && !IsRun(b.Value) ? Limits.BitMask : Limits.Bits;
        return BitTerm(head, a, b, limit, path);
    }

    private static Term? Plain(CoreOperation operation, Term a, BigInteger b) => operation switch
    {
        CoreOperation.BitAnd when b.IsZero => Term.Number(BigInteger.Zero),
        CoreOperation.BitAnd when b == BigInteger.MinusOne => a,
        CoreOperation.BitOr when b.IsZero => a,
        CoreOperation.BitOr when b == BigInteger.MinusOne => Term.Number(BigInteger.MinusOne),
        CoreOperation.BitXor when b.IsZero => a,
        CoreOperation.BitXor when b == BigInteger.MinusOne => Term.Subtract(Term.Number(BigInteger.MinusOne), a),
        _ => null,
    };

    private static bool IsRun(BigInteger mask)
    {
        if (mask.Sign < 0)
        {
            BigInteger low = -mask;
            return low.IsPowerOfTwo && low <= BigInteger.One << LastCount;
        }

        BigInteger shifted = mask;
        while (!shifted.IsZero && shifted.IsEven)
        {
            shifted >>= 1;
        }

        return (shifted + 1).IsPowerOfTwo && mask < BigInteger.One << LastCount;
    }

    private Term Shift(CorePrimitive primitive, Term value, Term count, PathState path, bool promise)
    {
        bool left = primitive.Operation == CoreOperation.ShiftLeft;
        bool maths = left && MathsShifts(program).Contains(primitive);
        bool proving = Proving(path);
        bool fixedCount = count.IsNumber && count.Value >= 0 && count.Value <= LastCount;
        string limit = count.IsNumber ? Limits.Bits : Limits.ShiftAmount;
        Formula countGoal = Ranges.Within(count, BigInteger.Zero, LastCount);
        Term result;
        Formula? bitsGoal = null;
        if (maths && fixedCount)
        {
            int k = (int)count.Value;
            result = Term.Multiply(Term.Number(BigInteger.One << k), value);
            bitsGoal = Ranges.Within(value, -(BigInteger.One << (LastCount - k)), (BigInteger.One << (LastCount - k)) - 1);
        }
        else if (maths && proving && count.IsNumber && count.Value > LastCount && Writable(count.Value) is { } power)
        {
            result = Term.Multiply(Term.Number(power), value);
        }
        else if (maths && proving)
        {
            return ((IntSym)Limited(Limits.ShiftAmount, CoreType.IntType, "shift", path)).Term;
        }
        else if (fixedCount && value.IsNumber && (!left || Fits(value.Value)))
        {
            int k = (int)count.Value;
            result = Term.Number(left ? (long)value.Value << k : value.Value >> k);
        }
        else
        {
            result = BitTerm(left ? LeftHead : RightHead, value, count, limit, path);
            if (maths)
            {
                bitsGoal = Formula.Equal(Term.Apply(RightHead, [result, count]), value);
            }
        }

        if (proving)
        {
            return result;
        }

        if (promise)
        {
            if (checking is not null && (!fixedCount || bitsGoal is not null))
            {
                ShiftSite(fixedCount ? Formula.True : countGoal, bitsGoal, path);
            }

            return result;
        }

        if (!fixedCount)
        {
            Found.Add(new Obligation(function.Name, ObligationKind.ShiftCount, null, primitive, primitive.Span, countGoal, path.Facts, LimitOf([count], path, division: false) ?? Limits.ShiftCount));
            path.Assume(countGoal);
        }

        return result;
    }

    private static BigInteger? Writable(BigInteger count)
    {
        if (count > 4 * ProofKernel.MaxDigits)
        {
            return null;
        }

        BigInteger power = BigInteger.One << (int)count;
        return power.ToString(System.Globalization.CultureInfo.InvariantCulture).Length <= ProofKernel.MaxDigits ? power : null;
    }

    private static bool Fits(BigInteger value) => value >= long.MinValue && value <= long.MaxValue;

    private void ShiftSite(Formula countGoal, Formula? bitsGoal, PathState path)
    {
        if (checking is not { } site)
        {
            return;
        }

        Formula goal = Formula.Both(countGoal, bitsGoal ?? Formula.True);
        string limit = bitsGoal is null ? site.Check is null ? Limits.InvariantArithmetic : Limits.PromiseShiftCount : site.Check is null ? Limits.InvariantNoBitsLost : Limits.NoBitsLost;
        Found.Add(new Obligation(function.Name, site.Kind, site.Helper, null, site.Span, goal, path.Facts, limit)
        {
            Check = site.Check,
        });
        path.Assume(goal);
    }

    private Term BitTerm(string head, Term a, Term b, string limit, PathState path)
    {
        Term term = Term.Apply(head, [a, b]);
        bitLimits.TryAdd(term.Text, limit);
        path.Note(limit);
        if (!Proving(path))
        {
            path.Assume(Ranges.Int(term));
        }

        return term;
    }

    private string? BitLimit(Term part) =>
        part.Kind == TermKind.Apply && IsBitHead(part.Head) && bitLimits.TryGetValue(part.Text, out string? limit) ? limit : null;

    private static HashSet<CoreExpression> Collect(CoreProgram program)
    {
        var found = new HashSet<CoreExpression>(ReferenceEqualityComparer.Instance);
        foreach (CoreFunction function in program.Functions.Concat(program.Lemmas).Concat(program.Tests))
        {
            IEnumerable<CoreExpression> maths = function.IsLemma || MathsShiftPlaces.Has(function.Name)
                ? CoreWalk.Expressions(function.Body)
                : CoreWalk.Statements(function.Body).OfType<CoreProof>().SelectMany(static p => CoreWalk.Expressions([p]));
            found.UnionWith(maths.Where(static e => e is CorePrimitive { Operation: CoreOperation.ShiftLeft }));
        }

        return found;
    }
}
