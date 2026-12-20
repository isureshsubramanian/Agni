using System.Numerics;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private bool? countsUsed;

    private readonly HashSet<string> countSteps = new(StringComparer.Ordinal);

    private readonly HashSet<string> oneRules = new(StringComparer.Ordinal);

    private readonly Dictionary<string, Formula> unfollowed = new(StringComparer.Ordinal);

    private bool CountsUsed => countsUsed ??= program.Functions.Any(static f => string.Equals(CoreNamedProperties.PropertyOf(f.Name), PropertyFacts.SameItems, StringComparison.Ordinal));

    private BoolSym? NamedProperty(string property, List<Sym> values, PathState path)
    {
        switch (property)
        {
            case PropertyFacts.IsSorted when values is [ListSym list]:
                if (SortOrder(list) is not { } order)
                {
                    path.Note(ItemsLimit(list.Element));
                    BoolSym ordered = Unfollowed(PropertyFacts.IsSorted + " " + list.Key);
                    path.Assume(Formula.IfThen(Formula.AtMost(list.Length, Term.Number(BigInteger.One)), ordered.Formula));
                    return ordered;
                }

                if (list.Written is int count && count <= WrittenLists.MostItems && Logic.Value(list.Start) == BigInteger.Zero)
                {
                    if (count == 1 && list.Element.Kind == CoreTypeKind.FloatType)
                    {
                        return new BoolSym(FloatTerms.NotNaN(At(list.List, Zero)));
                    }

                    return new BoolSym(PropertyFacts.SortedItems(list.List, count, order));
                }

                Formula sorted = PropertyFacts.Sorted(list.List, list.Start, list.End, names.Fresh("a"), names.Fresh("b"), order);
                if (list.Element.Kind == CoreTypeKind.FloatType)
                {
                    string itemIndex = names.Fresh("k");
                    Term index = Term.Name(itemIndex);
                    Formula inside = Formula.Both(Formula.AtMost(list.Start, index), Formula.Below(index, list.End));
                    Formula noNaN = Formula.Forall(itemIndex, Formula.IfThen(inside, FloatTerms.NotNaN(At(list.List, index))));
                    sorted = Formula.Both(sorted, noNaN);
                }

                return new BoolSym(sorted);
            case PropertyFacts.SameItems when values is [ListSym first, ListSym second]:
                if (!first.HasCodes || !second.HasCodes)
                {
                    if (string.Equals(first.Key, second.Key, StringComparison.Ordinal))
                    {
                        return new BoolSym(Formula.True);
                    }

                    path.Note(ItemsLimit(first.HasCodes ? second.Element : first.Element));
                    BoolSym same = Unfollowed(PropertyFacts.SameItems + " " + first.Key + " " + second.Key);
                    path.Assume(Formula.IfThen(same.Formula, Formula.Equal(first.Length, second.Length)));
                    path.Assume(Formula.IfThen(Formula.Both(Formula.Equal(first.Length, Zero), Formula.Equal(second.Length, Zero)), same.Formula));
                    return same;
                }

                CountSteps(first, path);
                CountSteps(second, path);
                return new BoolSym(PropertyFacts.Same(first.List, first.Start, first.End, second.List, second.Start, second.End, first.Length, second.Length, names.Fresh("v")));
            default:
                path.Note(Limits.Unknown);
                return null;
        }
    }

    private static Func<Term, Term, Formula>? SortOrder(ListSym list) => list.Element.Kind switch
    {
        CoreTypeKind.IntType or CoreTypeKind.Byte => Formula.AtMost,
        CoreTypeKind.Text => static (a, b) => Formula.AtMost(TextHeads.Compared(a, b), Term.Number(BigInteger.Zero)),
        CoreTypeKind.FloatType => static (a, b) => FloatTerms.Compare(CoreOperation.LessEqual, a, b),
        _ => null,
    };

    private BoolSym Unfollowed(string key)
    {
        if (!unfollowed.TryGetValue(key, out Formula? made))
        {
            made = Formula.Name(names.Fresh("p_property"));
            unfollowed.Add(key, made);
        }

        return new BoolSym(made);
    }

    private void CountSteps(ListSym list, PathState path)
    {
        string key = list.Key;
        if (IsWhole(list) || !countSteps.Add(key))
        {
            return;
        }

        Term last = PropertyFacts.Before(list.End);
        OneRule(At(list.List, last), path);
        path.Assume(StandardFacts.Use(StandardFacts.EmptyRule(), [list.List, list.Start, list.End]).Instance);
        path.Assume(StandardFacts.Use(StandardFacts.StepRule(), [list.List, list.Start, last, list.End]).Instance);
    }

    private static bool IsWhole(ListSym list) =>
        list.Start.IsNumber && list.Start.Value.IsZero && list.Length.Equals(Len(list.List));

    private void OneRule(Term item, PathState path)
    {
        if (oneRules.Add(item.Text))
        {
            path.Assume(StandardFacts.Use(StandardFacts.OneRule(), [item]).Instance);
        }
    }

    private void CountsAfterSet(ListSym source, ListSym made, Term index, Term placed, PathState path)
    {
        if (!CountsUsed || !source.HasCodes)
        {
            return;
        }

        Term old = At(source.List, Term.Add(source.Start, index));
        OneRule(old, path);
        OneRule(placed, path);
        path.Assume(PropertyFacts.AfterSet(made.List, made.Start, made.End, source.List, source.Start, source.End, old, placed, names.Fresh("v")));
    }

    private void CountsAfterPush(ListSym source, ListSym made, Term pushed, PathState path)
    {
        if (!CountsUsed || !source.HasCodes)
        {
            return;
        }

        OneRule(pushed, path);
        path.Assume(PropertyFacts.AfterPush(made.List, made.Start, made.End, source.List, source.Start, source.End, pushed, names.Fresh("v")));
    }

    private void CountsOfWritten(ListSym made, int count, PathState path)
    {
        if (!CountsUsed || !made.HasCodes || count > WrittenLists.MostItems)
        {
            return;
        }

        path.Assume(StandardFacts.Use(StandardFacts.EmptyRule(), [made.List, Zero, count == 0 ? made.End : Zero]).Instance);
        for (int i = 0; i < count; i++)
        {
            Term index = Term.Number(i);
            Term end = i == count - 1 ? made.End : Term.Number(i + 1);
            OneRule(At(made.List, index), path);
            path.Assume(StandardFacts.Use(StandardFacts.StepRule(), [made.List, Zero, index, end]).Instance);
        }
    }
}

public static class PropertyFacts
{
    public const string IsSorted = "is_sorted";

    public const string SameItems = "same_items";

    public const string CountName = "occ";

    public const string OneName = "one";

    private static Term Zero => Term.Number(BigInteger.Zero);

    private static Term One => Term.Number(BigInteger.One);

    public static Term Count(Term list, Term start, Term end, Term value) => Term.Apply(CountName, [list, start, end, value]);

    public static Term Indicator(Term item, Term value) => Term.Apply(OneName, [item, value]);

    private static Term At(Term list, Term index) => Term.Apply(Walker.ItemName, [list, index]);

    public static Term Before(Term end)
    {
        ArgumentNullException.ThrowIfNull(end);
        if (end.IsNumber)
        {
            return Term.Number(end.Value - BigInteger.One);
        }

        if (end.Kind == TermKind.Add && end.Args[1].IsNumber && end.Args[1].Value.IsOne)
        {
            return end.Args[0];
        }

        return Term.Subtract(end, One);
    }

    public static Formula Sorted(Term list, Term start, Term end, string a, string b) =>
        Sorted(list, start, end, a, b, Formula.AtMost);

    public static Formula Sorted(Term list, Term start, Term end, string a, string b, Func<Term, Term, Formula> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        Term first = Term.Name(a);
        Term second = Term.Name(b);
        Formula inside = Formula.AllOf([Formula.AtMost(start, first), Formula.Below(first, second), Formula.Below(second, end)]);
        return Formula.Forall(a, Formula.Forall(b, Formula.IfThen(inside, order(At(list, first), At(list, second)))));
    }

    public static Formula SortedItems(Term list, int count) => SortedItems(list, count, Formula.AtMost);

    public static Formula SortedItems(Term list, int count, Func<Term, Term, Formula> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        var pairs = new List<Formula>();
        for (int i = 0; i + 1 < count; i++)
        {
            pairs.Add(order(At(list, Term.Number(i)), At(list, Term.Number(i + 1))));
        }

        return Formula.AllOf(pairs);
    }

    public static Formula Same(Term firstList, Term firstStart, Term firstEnd, Term secondList, Term secondStart, Term secondEnd, Term firstLength, Term secondLength, string v)
    {
        Term value = Term.Name(v);
        return Formula.Both(
            Formula.Equal(firstLength, secondLength),
            Formula.Forall(v, Formula.Equal(Count(firstList, firstStart, firstEnd, value), Count(secondList, secondStart, secondEnd, value))));
    }

    public static Formula AfterSet(Term made, Term madeStart, Term madeEnd, Term source, Term sourceStart, Term sourceEnd, Term old, Term placed, string v)
    {
        Term value = Term.Name(v);
        return Formula.Forall(
            v,
            Formula.Equal(
                Term.Add(Count(made, madeStart, madeEnd, value), Indicator(old, value)),
                Term.Add(Count(source, sourceStart, sourceEnd, value), Indicator(placed, value))));
    }

    public static Formula AfterPush(Term made, Term madeStart, Term madeEnd, Term source, Term sourceStart, Term sourceEnd, Term pushed, string v)
    {
        Term value = Term.Name(v);
        return Formula.Forall(
            v,
            Formula.Equal(Count(made, madeStart, madeEnd, value), Term.Add(Count(source, sourceStart, sourceEnd, value), Indicator(pushed, value))));
    }
}
