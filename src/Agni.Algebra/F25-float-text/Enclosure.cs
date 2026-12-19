using System.Collections.ObjectModel;

namespace Agni.Algebra;

public static class Enclosure
{
    [Flags]
    public enum Classes
    {
        None = 0,
        NaN = 1,
        PositiveInfinity = 2,
        NegativeInfinity = 4,
        Finite = 8,
        All = NaN | PositiveInfinity | NegativeInfinity | Finite,
    }

    [Flags]
    public enum ZeroSigns
    {
        None = 0,
        Positive = 1,
        Negative = 2,
        Both = Positive | Negative,
    }

    [Flags]
    public enum BooleanValues
    {
        None = 0,
        False = 1,
        True = 2,
        Both = False | True,
    }

    public enum Arithmetic
    {
        Add,
        Subtract,
        Multiply,
        Divide,
    }

    public enum Comparison
    {
        Equal,
        NotEqual,
        Less,
        LessOrEqual,
        Greater,
        GreaterOrEqual,
    }

    public enum Status
    {
        Complete,
        BudgetUsed,
    }

    public sealed record Bounds
    {
        public Bounds(Rational lower, Rational upper)
        {
            ArgumentNullException.ThrowIfNull(lower);
            ArgumentNullException.ThrowIfNull(upper);
            if (lower > upper)
            {
                throw new ArgumentException("The lower bound must be at most the upper bound.", nameof(lower));
            }

            Lower = lower;
            Upper = upper;
        }

        public Rational Lower { get; }

        public Rational Upper { get; }

        internal Bounds Hull(Bounds other) =>
            new(Lower <= other.Lower ? Lower : other.Lower, Upper >= other.Upper ? Upper : other.Upper);
    }

    public sealed record InputFacts(
        Classes Classes = Classes.All,
        Bounds? FiniteBounds = null,
        ZeroSigns ZeroSigns = ZeroSigns.Both);

    public abstract record Expression
    {
        private protected Expression()
        {
        }
    }

    public abstract record NumberExpression : Expression
    {
        private protected NumberExpression()
        {
        }
    }

    public sealed record Input(string Name) : NumberExpression;

    public sealed record Constant(Binary64 Value) : NumberExpression;

    public sealed record Negate(NumberExpression Operand) : NumberExpression;

    public sealed record Binary(Arithmetic Operation, NumberExpression Left, NumberExpression Right) : NumberExpression;

    public sealed record Compare(Comparison Operation, NumberExpression Left, NumberExpression Right) : Expression;

    public abstract record NodeResult
    {
        private protected NodeResult()
        {
        }
    }

    public sealed record NumberResult : NodeResult
    {
        internal NumberResult(
            Classes nonFinite, Bounds? negative, Bounds? positive, ZeroSigns zeros, Bounds? outward = null)
        {
            Classes = nonFinite;
            NegativeBounds = negative;
            PositiveBounds = positive;
            ZeroSigns = zeros;
            bool hasZero = zeros != ZeroSigns.None;
            if (negative is not null || positive is not null || hasZero)
            {
                Classes |= Classes.Finite;
                Rational lower = negative?.Lower ?? (hasZero ? Rational.Zero : positive!.Lower);
                Rational upper = positive?.Upper ?? (hasZero ? Rational.Zero : negative!.Upper);
                FiniteBounds = outward ?? new Bounds(lower, upper);
            }
        }

        public Classes Classes { get; }

        public Bounds? FiniteBounds { get; }

        public ZeroSigns ZeroSigns { get; }

        internal Bounds? NegativeBounds { get; }

        internal Bounds? PositiveBounds { get; }
    }

    public sealed record ComparisonResult(BooleanValues Values) : NodeResult;

    public sealed record Evaluation(Status Status, IReadOnlyDictionary<Expression, NodeResult>? Nodes);

    private static readonly Rational Smallest = new Binary64(1).ToRational()!;
    private static readonly Rational Largest = new Binary64(0x7fefffffffffffffUL).ToRational()!;
    private static readonly Bounds Zero = new(Rational.Zero, Rational.Zero);

    public static Evaluation Evaluate(
        Expression expression,
        IReadOnlyDictionary<string, InputFacts> facts,
        ref int remainingWork)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentOutOfRangeException.ThrowIfNegative(remainingWork);

        var nodes = new Dictionary<Expression, NodeResult>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(Expression Node, bool ChildrenReady)>();
        pending.Push((expression, false));
        while (pending.TryPop(out var item))
        {
            if (nodes.ContainsKey(item.Node))
            {
                continue;
            }

            if (item.ChildrenReady)
            {
                nodes.Add(item.Node, EvaluateNode(item.Node, facts, nodes));
                continue;
            }

            if (remainingWork == 0)
            {
                return new Evaluation(Status.BudgetUsed, null);
            }

            remainingWork--;
            pending.Push((item.Node, true));
            switch (item.Node)
            {
                case Binary binary:
                    PushOperands(pending, binary.Left, binary.Right);
                    break;
                case Compare comparison:
                    PushOperands(pending, comparison.Left, comparison.Right);
                    break;
                case Negate negate:
                    ArgumentNullException.ThrowIfNull(negate.Operand);
                    pending.Push((negate.Operand, false));
                    break;
            }
        }

        return new Evaluation(Status.Complete, new ReadOnlyDictionary<Expression, NodeResult>(nodes));
    }

    private static void PushOperands(
        Stack<(Expression Node, bool ChildrenReady)> pending, NumberExpression left, NumberExpression right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        pending.Push((right, false));
        pending.Push((left, false));
    }

    private static NodeResult EvaluateNode(
        Expression expression,
        IReadOnlyDictionary<string, InputFacts> facts,
        Dictionary<Expression, NodeResult> nodes) => expression switch
    {
        Input input => FromFacts(facts.TryGetValue(input.Name, out InputFacts? known) ? known : new InputFacts()),
        Constant constant => FromConstant(constant.Value),
        Negate negate => Opposite((NumberResult)nodes[negate.Operand]),
        Binary binary => Calculate(binary.Operation, (NumberResult)nodes[binary.Left], (NumberResult)nodes[binary.Right]),
        Compare comparison => CompareValues(
            comparison.Operation, (NumberResult)nodes[comparison.Left], (NumberResult)nodes[comparison.Right]),
        _ => throw new ArgumentException("Unknown expression.", nameof(expression)),
    };

    private static NumberResult FromFacts(InputFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if ((facts.Classes & ~Classes.All) != 0 || (facts.ZeroSigns & ~ZeroSigns.Both) != 0)
        {
            throw new ArgumentException("Unknown floating-point class or zero sign.", nameof(facts));
        }

        Classes nonFinite = facts.Classes & ~Classes.Finite;
        if ((facts.Classes & Classes.Finite) == 0)
        {
            return new NumberResult(nonFinite, null, null, ZeroSigns.None);
        }

        Rational lower = facts.FiniteBounds?.Lower ?? -Largest;
        Rational upper = facts.FiniteBounds?.Upper ?? Largest;
        ZeroSigns zeros = lower.Sign <= 0 && upper.Sign >= 0 ? facts.ZeroSigns : ZeroSigns.None;
        return new NumberResult(nonFinite,
            SnapInward(Max(lower, -Largest), Min(upper, -Smallest)),
            SnapInward(Max(lower, Smallest), Min(upper, Largest)), zeros);
    }

    private static Bounds? SnapInward(Rational lower, Rational upper)
    {
        if (lower > upper)
        {
            return null;
        }

        Rational first = Binary64.RoundUp(lower).ToRational()!;
        Rational last = Binary64.RoundDown(upper).ToRational()!;
        return first <= last ? new Bounds(first, last) : null;
    }

    private static NumberResult FromConstant(Binary64 value)
    {
        var result = new Accumulator();
        switch (value.Class)
        {
            case Binary64Class.NaN:
                result.NonFinite = Classes.NaN;
                break;
            case Binary64Class.PositiveInfinity:
            case Binary64Class.NegativeInfinity:
                result.AddInfinity(value.IsNegative);
                break;
            case Binary64Class.PositiveZero:
            case Binary64Class.NegativeZero:
                result.AddZero(value.IsNegative);
                break;
            default:
                Rational exact = value.ToRational()!;
                result.AddBounds(value.IsNegative, new Bounds(exact, exact));
                break;
        }

        return result.Build();
    }

    private static NumberResult Opposite(NumberResult value)
    {
        Classes classes = value.Classes & Classes.NaN;
        if ((value.Classes & Classes.PositiveInfinity) != 0)
        {
            classes |= Classes.NegativeInfinity;
        }

        if ((value.Classes & Classes.NegativeInfinity) != 0)
        {
            classes |= Classes.PositiveInfinity;
        }

        ZeroSigns zeros = ZeroSigns.None;
        if ((value.ZeroSigns & ZeroSigns.Positive) != 0)
        {
            zeros |= ZeroSigns.Negative;
        }

        if ((value.ZeroSigns & ZeroSigns.Negative) != 0)
        {
            zeros |= ZeroSigns.Positive;
        }

        return new NumberResult(
            classes, Reverse(value.PositiveBounds), Reverse(value.NegativeBounds), zeros, Reverse(value.FiniteBounds));
    }

    private static Bounds? Reverse(Bounds? bounds) =>
        bounds is null ? null : new Bounds(-bounds.Upper, -bounds.Lower);

    private enum Kind
    {
        NegativeInfinity,
        NegativeFinite,
        NegativeZero,
        PositiveZero,
        PositiveFinite,
        PositiveInfinity,
        NaN,
    }

    private readonly record struct Part(Kind Kind, Bounds? Bounds = null)
    {
        public bool IsNegative => Kind <= Kind.NegativeZero;

        public bool IsZero => Kind is Kind.NegativeZero or Kind.PositiveZero;

        public bool IsInfinity => Kind is Kind.NegativeInfinity or Kind.PositiveInfinity;

        public int Order => Kind == Kind.PositiveZero ? (int)Kind.NegativeZero : (int)Kind;
    }

    private static IEnumerable<Part> Parts(NumberResult value)
    {
        if ((value.Classes & Classes.NegativeInfinity) != 0)
        {
            yield return new Part(Kind.NegativeInfinity);
        }

        if (value.NegativeBounds is { } negative)
        {
            yield return new Part(Kind.NegativeFinite, negative);
        }

        if ((value.ZeroSigns & ZeroSigns.Negative) != 0)
        {
            yield return new Part(Kind.NegativeZero, Zero);
        }

        if ((value.ZeroSigns & ZeroSigns.Positive) != 0)
        {
            yield return new Part(Kind.PositiveZero, Zero);
        }

        if (value.PositiveBounds is { } positive)
        {
            yield return new Part(Kind.PositiveFinite, positive);
        }

        if ((value.Classes & Classes.PositiveInfinity) != 0)
        {
            yield return new Part(Kind.PositiveInfinity);
        }

        if ((value.Classes & Classes.NaN) != 0)
        {
            yield return new Part(Kind.NaN);
        }
    }

    private static NumberResult Calculate(Arithmetic operation, NumberResult left, NumberResult right)
    {
        if (operation == Arithmetic.Subtract)
        {
            right = Opposite(right);
            operation = Arithmetic.Add;
        }

        if (operation is not (Arithmetic.Add or Arithmetic.Multiply or Arithmetic.Divide))
        {
            throw new ArgumentOutOfRangeException(nameof(operation));
        }

        var result = new Accumulator();
        Part[] rightParts = [.. Parts(right)];
        foreach (Part a in Parts(left))
        {
            foreach (Part b in rightParts)
            {
                if (a.Kind == Kind.NaN || b.Kind == Kind.NaN)
                {
                    result.NonFinite |= Classes.NaN;
                }
                else if (operation == Arithmetic.Add)
                {
                    AddPair(result, a, b);
                }
                else
                {
                    MultiplyOrDividePair(result, a, b, operation == Arithmetic.Divide);
                }
            }
        }

        return result.Build();
    }

    private static void AddPair(Accumulator result, Part a, Part b)
    {
        if (a.IsInfinity && b.IsInfinity && a.Kind != b.Kind)
        {
            result.NonFinite |= Classes.NaN;
        }
        else if (a.IsInfinity || b.IsInfinity)
        {
            result.AddInfinity(a.IsInfinity ? a.IsNegative : b.IsNegative);
        }
        else if (a.IsZero && b.IsZero)
        {
            result.AddZero(a.IsNegative && b.IsNegative);
        }
        else
        {
            result.AddRounded(a.Bounds!.Lower + b.Bounds!.Lower, a.Bounds!.Upper + b.Bounds!.Upper);
        }
    }

    private static void MultiplyOrDividePair(Accumulator result, Part a, Part b, bool divide)
    {
        bool negative = a.IsNegative != b.IsNegative;
        if (divide ? (a.IsInfinity && b.IsInfinity) || (a.IsZero && b.IsZero)
                   : (a.IsInfinity && b.IsZero) || (a.IsZero && b.IsInfinity))
        {
            result.NonFinite |= Classes.NaN;
        }
        else if (a.IsInfinity || (divide ? b.IsZero : b.IsInfinity))
        {
            result.AddInfinity(negative);
        }
        else if (a.IsZero || (divide ? b.IsInfinity : b.IsZero))
        {
            result.AddZero(negative);
        }
        else
        {
            Bounds x = a.Bounds!;
            Bounds y = b.Bounds!;
            Rational ll = divide ? x.Lower / y.Lower : x.Lower * y.Lower;
            Rational lh = divide ? x.Lower / y.Upper : x.Lower * y.Upper;
            Rational hl = divide ? x.Upper / y.Lower : x.Upper * y.Lower;
            Rational hh = divide ? x.Upper / y.Upper : x.Upper * y.Upper;
            result.AddRounded(Min(Min(ll, lh), Min(hl, hh)), Max(Max(ll, lh), Max(hl, hh)));
        }
    }

    private sealed class Accumulator
    {
        public Classes NonFinite { get; set; }

        private Bounds? Negative { get; set; }

        private Bounds? Positive { get; set; }

        private ZeroSigns Zeros { get; set; }

        private Bounds? Outward { get; set; }

        public void AddInfinity(bool negative) =>
            NonFinite |= negative ? Classes.NegativeInfinity : Classes.PositiveInfinity;

        public void AddZero(bool negative)
        {
            Zeros |= negative ? ZeroSigns.Negative : ZeroSigns.Positive;
            Include(Zero);
        }

        public void AddBounds(bool negative, Bounds bounds)
        {
            Include(bounds);
            if (negative)
            {
                Negative = Negative?.Hull(bounds) ?? bounds;
            }
            else
            {
                Positive = Positive?.Hull(bounds) ?? bounds;
            }
        }

        public void AddRounded(Rational lower, Rational upper)
        {
            Binary64 first = Binary64.RoundNearest(lower);
            Binary64 last = Binary64.RoundNearest(upper);
            if (first.Class == Binary64Class.NegativeInfinity)
            {
                AddInfinity(true);
            }

            if (last.Class == Binary64Class.PositiveInfinity)
            {
                AddInfinity(false);
            }

            if (first.Class == Binary64Class.NegativeZero || last.Class == Binary64Class.NegativeZero)
            {
                AddZero(true);
            }

            if (first.Class == Binary64Class.PositiveZero || last.Class == Binary64Class.PositiveZero
                || (lower.Sign <= 0 && upper.Sign >= 0))
            {
                AddZero(false);
            }

            if (first.Class == Binary64Class.PositiveInfinity || last.Class == Binary64Class.NegativeInfinity)
            {
                return;
            }

            Rational lo = Binary64.RoundDown(lower).ToRational() ?? -Largest;
            Rational hi = Binary64.RoundUp(upper).ToRational() ?? Largest;
            Include(new Bounds(lo, hi));
            if (first.IsNegative && first.Class != Binary64Class.NegativeZero)
            {
                AddBounds(true, new Bounds(lo, Min(hi, -Smallest)));
            }

            if (!last.IsNegative && last.Class != Binary64Class.PositiveZero)
            {
                AddBounds(false, new Bounds(Max(lo, Smallest), hi));
            }
        }

        public NumberResult Build() => new(NonFinite, Negative, Positive, Zeros, Outward);

        private void Include(Bounds bounds) => Outward = Outward?.Hull(bounds) ?? bounds;
    }

    [Flags]
    private enum Relations
    {
        None = 0,
        Less = 1,
        Equal = 2,
        Greater = 4,
        Unordered = 8,
        All = Less | Equal | Greater | Unordered,
    }

    private static ComparisonResult CompareValues(Comparison operation, NumberResult left, NumberResult right)
    {
        Relations whenTrue = operation switch
        {
            Comparison.Equal => Relations.Equal,
            Comparison.NotEqual => Relations.All & ~Relations.Equal,
            Comparison.Less => Relations.Less,
            Comparison.LessOrEqual => Relations.Less | Relations.Equal,
            Comparison.Greater => Relations.Greater,
            Comparison.GreaterOrEqual => Relations.Greater | Relations.Equal,
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };

        Relations possible = Relations.None;
        Part[] rightParts = [.. Parts(right)];
        foreach (Part a in Parts(left))
        {
            foreach (Part b in rightParts)
            {
                possible |= Relate(a, b);
            }
        }

        BooleanValues result = BooleanValues.None;
        if ((possible & whenTrue) != 0)
        {
            result |= BooleanValues.True;
        }

        if ((possible & ~whenTrue) != 0)
        {
            result |= BooleanValues.False;
        }

        return new ComparisonResult(result);
    }

    private static Relations Relate(Part a, Part b)
    {
        if (a.Kind == Kind.NaN || b.Kind == Kind.NaN)
        {
            return Relations.Unordered;
        }

        if (a.Order != b.Order)
        {
            return a.Order < b.Order ? Relations.Less : Relations.Greater;
        }

        if (a.Bounds is not { } x || b.Bounds is not { } y)
        {
            return Relations.Equal;
        }

        Relations result = Relations.None;
        if (x.Lower < y.Upper)
        {
            result |= Relations.Less;
        }

        if (x.Upper > y.Lower)
        {
            result |= Relations.Greater;
        }

        if (x.Lower <= y.Upper && y.Lower <= x.Upper)
        {
            result |= Relations.Equal;
        }

        return result;
    }

    private static Rational Min(Rational a, Rational b) => a <= b ? a : b;

    private static Rational Max(Rational a, Rational b) => a >= b ? a : b;
}
