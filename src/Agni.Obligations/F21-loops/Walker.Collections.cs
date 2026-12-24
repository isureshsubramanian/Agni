using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    public const string LengthName = "len";

    public const string ItemName = "at";

    private const long LargestCount = int.MaxValue;

    private List<Formula>? guards;

    private int unmodeledPromiseFits;

    private readonly List<Formula> binders = [];

    private readonly HashSet<string> inlining = new(StringComparer.Ordinal);

    private int writtenItemVisits;

    private readonly Dictionary<string, int> mostWrittenItemVisitsByEnsures = new(StringComparer.Ordinal);

    private int ensuresWrittenItemVisits;

    private int allWrittenItemVisits;

    private static Term Len(Term list) => Term.Apply(LengthName, [list]);

    private static Term At(Term list, Term index) => Term.Apply(ItemName, [list, index]);

    private static Term Zero => Term.Number(BigInteger.Zero);

    private ListSym FreshList(CoreType element, string hint, PathState path)
    {
        Term list = Term.Name(names.Fresh(hint));
        Term length = Len(list);
        path.Assume(Ranges.Within(length, BigInteger.Zero, LargestCount));
        if (element.Kind == CoreTypeKind.Text)
        {
            Term k = Term.Name(names.Fresh("k"));
            Term item = At(list, k);
            path.Assume(Formula.Forall(k.Text, Formula.IfThen(
                Formula.Both(Formula.AtMost(Zero, k), Formula.Below(k, length)),
                Formula.Both(Formula.AtMost(Zero, item), NotTooLong(item)))));
        }

        return new ListSym(list, Zero, length, element) { ItemsFit = LimitedToInt(path) ? Formula.True : null };
    }

    private static Term? ItemTerm(Sym value) => value switch
    {
        IntSym number => number.Term,
        TextSym text => text.Code,
        _ => null,
    };

    private void Guard(Formula condition, PathState path, bool promise)
    {
        if (promise && guards is not null)
        {
            if (condition.Kind != FormulaKind.True)
            {
                guards.Add(condition);
            }
        }
        else
        {
            path.Assume(condition);
        }
    }

    private bool ShownInProof(CorePrimitive primitive, Formula condition, PathState path, bool promise, string unproved)
    {
        if (promise || !Proving(path))
        {
            return false;
        }

        if (condition.Kind != FormulaKind.True)
        {
            Found.Add(new Obligation(function.Name, ObligationKind.ProofStep, null, null, primitive.Span, condition, path.Facts, unproved));
            path.Assume(condition);
        }

        return true;
    }

    private void ListGuard(CorePrimitive primitive, Formula inside, Term[] indexes, PathState path, bool promise)
    {
        if (ShownInProof(primitive, inside, path, promise, Limits.PlaceInProof))
        {
            return;
        }

        if (promise || !primitive.Written || primitive.Span.Length == 0)
        {
            Guard(inside, path, promise);
            return;
        }

        string limit = LimitOf(indexes, path, division: false) ?? Limits.ListInRange;
        Found.Add(new Obligation(function.Name, ObligationKind.ListInRange, null, primitive, primitive.Span, inside, path.Facts, limit));
        path.Assume(inside);
    }

    private void UnknownListGuard(CorePrimitive primitive, List<Sym> values, PathState path, bool promise)
    {
        if (promise || Proving(path) || !primitive.Written || primitive.Span.Length == 0
            || primitive.Operation is not (CoreOperation.ListGet or CoreOperation.ListSlice or CoreOperation.ListSet))
        {
            return;
        }

        Term length = Term.Name(names.Fresh("llen"));
        Term[] indexes = [.. values.Skip(1).OfType<IntSym>().Select(static v => v.Term)];
        Formula inside = (primitive.Operation, indexes) switch
        {
            (CoreOperation.ListGet or CoreOperation.ListSet, [Term index]) => Formula.Both(Formula.AtMost(Zero, index), Formula.Below(index, length)),
            (CoreOperation.ListSlice, [Term from, Term to]) => Formula.AllOf([Formula.AtMost(Zero, from), Formula.AtMost(from, to), Formula.AtMost(to, length)]),
            _ => Formula.False,
        };
        string limit = LimitOf(indexes, path, division: false) ?? Limits.ListInRange;
        Found.Add(new Obligation(function.Name, ObligationKind.ListInRange, null, primitive, primitive.Span, inside, path.Facts, limit));
    }

    private static Formula Inside(ListSym list, Term index) =>
        Formula.Both(Formula.AtMost(Zero, index), Formula.Below(index, list.Length));

    private Formula Has(ListSym list, Term value)
    {
        Term k = Term.Name(names.Fresh("k"));
        return Formula.Exists(
            k.Text,
            Formula.Both(Formula.Both(Formula.AtMost(list.Start, k), Formula.Below(k, list.End)), Formula.Equal(At(list.List, k), value)));
    }

    private Sym? Collection(CorePrimitive primitive, List<Sym> values, PathState path, bool promise)
    {
        switch (primitive.Operation)
        {
            case CoreOperation.ListMake:
            {
                CoreType element = primitive.Type.Arguments[0];
                Term list = Term.Name(names.Fresh("list"));
                path.Assume(Formula.Equal(Len(list), Term.Number(values.Count)));
                for (int i = 0; i < values.Count; i++)
                {
                    if (ItemTerm(values[i]) is { } item)
                    {
                        path.Assume(Formula.Equal(At(list, Term.Number(i)), item));
                    }
                }

                var written = new ListSym(list, Zero, Len(list), element)
                {
                    Written = values.Count,
                    MadeItems = NeverRuns(path) ? [.. values] : null,
                    ItemsFit = NeverRuns(path) ? null : Formula.True,
                    Items = element.Kind == CoreTypeKind.Text && values.All(static v => v is TextSym) ? [.. values] : null,
                };
                if (values.All(static v => v is IntSym or TextSym))
                {
                    CountsOfWritten(written, values.Count, path);
                }

                return written;
            }

            case CoreOperation.ListLength when values[0] is ListSym list:
                return new IntSym(list.Length);
            case CoreOperation.ListGet when values is [ListSym list, IntSym index]:
                return ReadListItem(list, index.Term, path, promise, primitive);
            case CoreOperation.ListSlice when values is [ListSym list, IntSym from, IntSym to]:
            {
                Formula valid = Formula.AllOf([Formula.AtMost(Zero, from.Term), Formula.AtMost(from.Term, to.Term), Formula.AtMost(to.Term, list.Length)]);
                ListGuard(primitive, valid, [from.Term, to.Term], path, promise);
                return new ListSym(list.List, Term.Add(list.Start, from.Term), Term.Subtract(to.Term, from.Term), list.Element)
                {
                    ElementRange = list.ElementRange,
                    MadeItems = list.MadeItems,
                    ItemsFit = list.ItemsFit,
                    ViewValid = Formula.Both(list.ViewValid, valid),
                };
            }
            case CoreOperation.ListPush when values is [ListSym list, Sym pushed]:
            {
                ListSym made = Copied(list, null, Term.Add(list.Length, Term.Number(BigInteger.One)), pushed, path);
                if (ItemTerm(pushed) is { } item && list.HasCodes)
                {
                    path.Assume(Formula.Equal(At(made.List, list.Length), item));
                    CountsAfterPush(list, made, item, path);
                }

                return made;
            }

            case CoreOperation.ListSet when values is [ListSym list, IntSym index, Sym placed]:
            {
                IndexGuard(primitive, Inside(list, index.Term), [index.Term], path, promise);
                ListSym made = Copied(list, index.Term, list.Length, placed, path);
                if (ItemTerm(placed) is { } item && list.HasCodes)
                {
                    path.Assume(Formula.Equal(At(made.List, index.Term), item));
                    CountsAfterSet(list, made, index.Term, item, path);
                }

                return made;
            }

            case CoreOperation.SetMake when values[0] is ListSym list:
                return MadeSet(list, primitive.Type.Arguments[0], path);
            case CoreOperation.SetItems when values[0] is SetSym set:
                return set.Items;
            case CoreOperation.SetLength when values[0] is SetSym set:
                return new IntSym(set.Items.Length);
            case CoreOperation.SetContains when values is [SetSym set, Sym item] && set.Items.HasCodes && ItemTerm(item) is { } code:
                return new BoolSym(Has(set.Items, code));
            default:
                return null;
        }
    }

    private Sym ReadListItem(ListSym list, Term index, PathState path, bool promise, CorePrimitive? primitive = null)
    {
        Formula inside = Formula.Both(list.ViewValid, Inside(list, index));
        if (primitive is null)
        {
            Guard(inside, path, promise);
        }
        else
        {
            ListGuard(primitive, inside, [index], path, promise);
        }

        Term position = Term.Add(list.Start, index);
        if (ParallelItemAt(list, position, inside, path, promise) is { } result)
        {
            return result;
        }

        Term item = At(list.List, position);
        Sym? read = null;
        if (list.HasTexts)
        {
            read = TextItem(item, path);
        }
        else if (list.Element.Kind == CoreTypeKind.FloatType)
        {
            read = FloatItem(item, path);
        }
        else if (list.HasNumbers)
        {
            if (binders.Count == 0 && list.Element.Kind == CoreTypeKind.Byte)
            {
                path.Assume(promise ? Formula.IfThen(inside, Ranges.Within(item, BigInteger.Zero, 255)) : Ranges.Within(item, BigInteger.Zero, 255));
            }
            else if (binders.Count == 0 && (!NeverRuns(path) || list.ItemsFit is { Kind: FormulaKind.True }))
            {
                path.Assume(promise ? Formula.IfThen(inside, Ranges.Int(item)) : Ranges.Int(item));
            }

            read = new IntSym(item);
        }

        if (read is not null)
        {
            if (binders.Count == 0)
            {
                AssumeRange(list.ElementRange, read, promise ? inside : Formula.True, path);
            }

            return read;
        }

        path.Note(ItemsLimit(list.Element));
        return FreshReal(list.Element, null, "item", path);
    }

    private ListSym Copied(ListSym list, Term? changed, Term length, Sym added, PathState path)
    {
        Term made = Term.Name(names.Fresh("list"));
        path.Assume(Formula.Equal(Len(made), length));
        if (HoldsItemTerms(list))
        {
            Term k = Term.Name(names.Fresh("k"));
            Formula inside = Formula.Both(Formula.AtMost(Zero, k), Formula.Below(k, list.Length));
            if (changed is not null)
            {
                inside = Formula.Both(inside, Formula.Not(Formula.Equal(k, changed)));
            }

            path.Assume(Formula.Forall(k.Text, Formula.Implies(inside, Formula.Equal(At(made, k), At(list.List, Term.Add(list.Start, k))))));
        }

        return new ListSym(made, Zero, Len(made), list.Element)
        {
            ItemsFit = NeverRuns(path) ? Formula.Both(ItemsFit(list, path), InputFits(added, path)) : Formula.True,
        };
    }

    private SetSym MadeSet(ListSym source, CoreType element, PathState path)
    {
        ListSym made = FreshList(element, "set", path);
        var items = new ListSym(made.List, made.Start, made.Length, made.Element) { ItemsFit = source.ItemsFit, MadeItems = source.MadeItems };
        path.Assume(Formula.AtMost(items.Length, source.Length));
        if (source.HasCodes)
        {
            Term k = Term.Name(names.Fresh("k"));
            path.Assume(Formula.Forall(
                k.Text,
                Formula.Implies(Inside(items, k), Has(source, At(items.List, k)))));
            Term j = Term.Name(names.Fresh("k"));
            path.Assume(Formula.Forall(
                j.Text,
                Formula.Implies(
                    Formula.Both(Formula.AtMost(source.Start, j), Formula.Below(j, source.End)),
                    Has(items, At(source.List, j)))));
        }

        return new SetSym(items);
    }

    private static string ItemsLimit(CoreType element) => element.Kind switch
    {
        CoreTypeKind.Record or CoreTypeKind.Choice => Limits.RecordItems,
        CoreTypeKind.IntType or CoreTypeKind.Byte => Limits.Collections,
        _ => Limits.OtherItems,
    };

    private static string CollectionLimit(CoreType collection) => collection.Kind switch
    {
        CoreTypeKind.Map => Limits.Maps,
        CoreTypeKind.List or CoreTypeKind.Set when collection.Arguments.Count > 0 => ItemsLimit(collection.Arguments[0]),
        _ => Limits.Collections,
    };

    private Sym Quantified(CoreFunction helper, CoreQuantifierLoop quantifier, Dictionary<int, Sym> scope, PathState path)
    {
        Term k = Term.Name(names.Fresh("k"));
        Formula range;
        int? written = null;
        if (quantifier.Items is { } items)
        {
            if (Read(items, scope, path) is not ListSym list || !HoldsItemTerms(list))
            {
                path.Note(CollectionLimit(items.Type));
                return Fresh(CoreType.Bool, "all", path, 0);
            }

            if (list.Written is int count && count <= WrittenLists.MostItems && Logic.Value(list.Start) == BigInteger.Zero)
            {
                written = count;
            }

            if (written is not null && list.Items is { } known && known.Count == written)
            {
                return EachWrittenItem(helper, quantifier, known, scope, path);
            }

            range = Formula.Both(Formula.AtMost(list.Start, k), Formula.Below(k, list.End));
            scope[quantifier.Item.Index] = list.HasNumbers ? new IntSym(At(list.List, k))
                : list.HasTexts ? new TextSym(At(list.List, k))
                : new FloatSym(At(list.List, k));
        }
        else
        {
            Term low = AsTerm(Read(quantifier.Index, scope, path), path);
            Term high = AsTerm(Read(quantifier.End, scope, path), path);
            range = Formula.Both(Formula.AtMost(low, k), Formula.Below(k, high));
            scope[quantifier.Item.Index] = new IntSym(k);
        }

        var savedFacts = path.Facts;
        var savedMemo = path.Memo;
        List<Formula>? outer = guards;
        guards = [];
        binders.Add(range);
        Formula? body = null;
        try
        {
            if (Statements(helper, quantifier.BodyPrelude, scope, path, top: false, out _))
            {
                body = AsFormula(Eval(quantifier.Body, scope, path, promise: true), path);
            }
        }
        finally
        {
            binders.RemoveAt(binders.Count - 1);
        }

        List<Formula> inside = guards;
        Formula inner = Formula.Both(Formula.AllOf(inside), body ?? Formula.False);
        guards = outer;
        var added = path.Facts.Skip(savedFacts.Count).ToList();
        path.Facts = savedFacts;
        path.Memo = savedMemo;
        bool needsItemFacts = added.Any(f => Substitution.Mentions(f, k.Text)) || UsesNameMadeAfter(inner, MadeNumber(k.Text), []);
        bool follows = body is not null && !needsItemFacts;
        if (follows && added.Count > 0)
        {
            path.Assume(Formula.Forall(k.Text, Formula.IfThen(range, Formula.AllOf(added))));
        }

        LookupsInRange(k, range, inside, path);
        if (!follows)
        {
            path.Note(body is null ? Limits.Quantifier : Limits.QuantifierItemFacts);
            return Fresh(CoreType.Bool, "all", path, 0);
        }

        if (written is int n)
        {
            return new BoolSym(EachItem(inner, k.Text, n, quantifier.IsForall));
        }

        if (quantifier.IsForall)
        {
            Formula rule = Formula.IfThen(range, inner);
            return new BoolSym(rule.Kind == FormulaKind.True ? Formula.True : Formula.Forall(k.Text, rule));
        }

        Formula some = Formula.Both(range, inner);
        return new BoolSym(some.Kind == FormulaKind.False ? Formula.False : Formula.Exists(k.Text, some));
    }

    private static bool UsesNameMadeAfter(Formula formula, int number, ImmutableHashSet<string> bound)
    {
        ImmutableHashSet<string> inside = formula.IsQuantifier ? bound.Add(formula.Head) : bound;
        return (formula.Kind == FormulaKind.Name && MadeNumber(formula.Head) > number)
            || formula.Terms.Any(t => UsesNameMadeAfter(t, number, inside))
            || formula.Parts.Any(p => UsesNameMadeAfter(p, number, inside));
    }

    private static bool UsesNameMadeAfter(Term term, int number, ImmutableHashSet<string> bound) =>
        term.Kind == TermKind.Name
            ? MadeNumber(term.Head) > number && !bound.Contains(term.Head)
            : term.Args.Any(a => UsesNameMadeAfter(a, number, bound));

    private static int MadeNumber(string name) =>
        int.TryParse(name.AsSpan(name.LastIndexOf('_') + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : 0;

    private Sym EachWrittenItem(CoreFunction helper, CoreQuantifierLoop quantifier, IReadOnlyList<Sym> items, Dictionary<int, Sym> scope, PathState path)
    {
        Formula result = quantifier.IsForall ? Formula.True : Formula.False;
        foreach (Sym item in items)
        {
            Formula reached = quantifier.IsForall ? result : Formula.Negate(result);
            if (Logic.Value(reached) == false)
            {
                break;
            }

            CountWrittenItemVisit();
            if (writtenItemVisits > ObligationGenerator.MaxPaths || ++allWrittenItemVisits > ObligationGenerator.MaxPaths * 32 || Found.Count > ObligationGenerator.MaxObligations)
            {
                throw new TooManyPaths();
            }

            var itemScope = new Dictionary<int, Sym>(scope) { [quantifier.Item.Index] = item };
            Formula? body = null;
            Conditioned(reached, path, () =>
            {
                if (!Statements(helper, quantifier.BodyPrelude, itemScope, path, top: false, out _))
                {
                    return false;
                }

                body = AsFormula(Eval(quantifier.Body, itemScope, path, promise: true), path);
                return true;
            });
            if (body is null)
            {
                path.Note(Limits.Quantifier);
                return Fresh(CoreType.Bool, "all", path, 0);
            }

            result = quantifier.IsForall ? Formula.Both(result, body) : Formula.Either(result, body);
        }

        return new BoolSym(result);
    }

    private void CountWrittenItemVisit()
    {
        if (checking is { Kind: ObligationKind.Ensures, Helper: { } helper })
        {
            if (++ensuresWrittenItemVisits <= mostWrittenItemVisitsByEnsures.GetValueOrDefault(helper))
            {
                return;
            }

            mostWrittenItemVisitsByEnsures[helper] = ensuresWrittenItemVisits;
        }

        writtenItemVisits++;
    }

    private static Formula EachItem(Formula inner, string k, int count, bool all)
    {
        Formula result = all ? Formula.True : Formula.False;
        for (int i = count - 1; i >= 0; i--)
        {
            Formula item = Substitution.Replace(inner, k, Term.Number(i));
            result = all ? Formula.Both(item, result) : Formula.Either(item, result);
        }

        return result;
    }

    private void LookupsInRange(Term k, Formula range, List<Formula> inside, PathState path)
    {
        if (checking is not { } site || inside.Count == 0)
        {
            return;
        }

        Formula goal = Formula.Forall(k.Text, Formula.IfThen(range, Formula.AllOf(inside)));
        if (goal.Kind == FormulaKind.True)
        {
            return;
        }

        Found.Add(new Obligation(
            function.Name,
            site.Kind,
            site.Helper,
            null,
            site.Span,
            goal,
            path.Facts.AddRange(binders),
            site.Check is null ? Limits.InvariantLookup : Limits.PromiseLookup)
        {
            Check = site.Check,
        });
    }

    private bool Statements(CoreFunction helper, IReadOnlyList<CoreStatement> statements, Dictionary<int, Sym> scope, PathState path, bool top, out Sym? returned)
    {
        returned = null;
        foreach (CoreStatement statement in statements)
        {
            switch (statement)
            {
                case CoreSet set:
                    scope[set.Local.Index] = Eval(set.Value, scope, path, promise: true);
                    break;
                case CoreLoop { Quantifier: { } quantifier }:
                    scope[quantifier.Result.Index] = Quantified(helper, quantifier, scope, path);
                    break;
                case CoreIf choice:
                    if (!Branches(helper, choice, scope, path))
                    {
                        return false;
                    }

                    break;
                case CoreJump { Kind: CoreJumpKind.Return, Value: { } value } when top:
                    returned = Eval(value, scope, path, promise: true);
                    return true;
                case CoreCheck { IsRangeFit: true } fit when guards is not null:
                {
                    int known = path.Limits.Count;
                    Formula condition = Truth(fit.Condition, scope, path, promise: true);
                    bool atEntry = string.Equals(entryFitHelper, helper.Name, StringComparison.Ordinal);
                    if ((checking is not null || atEntry) && program.ModuleAt(helper.Span)?.IsPackage != true && !Proving(path))
                    {
                        AddInnerCheck(fit, condition, path, known);
                    }

                    if (!atEntry)
                    {
                        unmodeledPromiseFits++;
                        path.Note(Limits.NestedPromise);
                    }

                    guards.Add(condition);
                    break;
                }

                case CoreCheck { Kind: CoreCheckKind.Requires } check when guards is not null:
                    guards.Add(Truth(check.Condition, scope, path, promise: true));
                    break;
                default:
                    path.Note(Limits.NestedPromise);
                    return false;
            }
        }

        return true;
    }

    private bool Branches(CoreFunction helper, CoreIf choice, Dictionary<int, Sym> scope, PathState path)
    {
        Formula condition = Truth(choice.Condition, scope, path, promise: true);
        var whenTrue = new Dictionary<int, Sym>(scope);
        var whenFalse = new Dictionary<int, Sym>(scope);
        if (!Conditioned(condition, path, () => Statements(helper, choice.Then, whenTrue, path, top: false, out _))
            || !Conditioned(Formula.Negate(condition), path, () => Statements(helper, choice.Else, whenFalse, path, top: false, out _)))
        {
            return false;
        }

        foreach (int key in whenTrue.Keys.Union(whenFalse.Keys).Order())
        {
            if (whenTrue.TryGetValue(key, out Sym? a) && whenFalse.TryGetValue(key, out Sym? b))
            {
                scope[key] = ReferenceEquals(a, b) ? a : Merge(condition, a, b, helper.Locals[key].Type, path);
            }
        }

        return true;
    }

    private bool Conditioned(Formula condition, PathState path, Func<bool> run)
    {
        var saved = path.Facts;
        var memo = path.Memo;
        int known = guards?.Count ?? 0;
        path.Facts = saved.Add(condition);
        bool done = run();
        var added = path.Facts.Skip(saved.Count + 1).ToList();
        path.Facts = saved;
        path.Memo = memo;
        path.Assume(Formula.IfThen(condition, Formula.AllOf(added)));
        WrapGuards(condition, known);
        return done;
    }

    private void WrapGuards(Formula condition, int known)
    {
        if (guards is null || guards.Count <= known)
        {
            return;
        }

        var inner = guards.Skip(known).ToList();
        guards.RemoveRange(known, inner.Count);
        guards.Add(Formula.IfThen(condition, Formula.AllOf(inner)));
    }

    private Sym? InlineValue(string helperName, List<Sym> arguments, PathState path)
    {
        if (facts.Find(helperName) is not { } helper || arguments.Count > helper.Parameters.Count)
        {
            path.Note(Limits.Unknown);
            return null;
        }

        var scope = new Dictionary<int, Sym>();
        for (int i = 0; i < helper.Parameters.Count; i++)
        {
            CoreLocal parameter = helper.Parameters[i];
            if (i < arguments.Count)
            {
                scope[parameter.Index] = arguments[i];
            }
            else
            {
                path.Note(Limits.Old);
                scope[parameter.Index] = Fresh(parameter.Type, "old", path, 0);
            }
        }

        if (!inlining.Add(helperName))
        {
            path.Note(Limits.SelfInlined);
            return null;
        }

        List<Formula>? outer = guards;
        guards = [];
        int previousFits = unmodeledPromiseFits;
        bool done;
        Sym? value;
        try
        {
            done = Statements(helper, helper.Body, scope, path, top: true, out value);
        }
        finally
        {
            inlining.Remove(helperName);
        }

        List<Formula> mine = guards;
        guards = outer;
        if (!done || previousFits != unmodeledPromiseFits)
        {
            return null;
        }

        switch (value)
        {
            case BoolSym truth:
                return mine.Count == 0 ? truth : new BoolSym(Formula.Both(Formula.AllOf(mine), truth.Formula));
            case IntSym or FloatSym when mine.Count == 0:
                return value;
            case null:
                path.Note(Limits.Unknown);
                return null;
            default:
                path.Note(Limits.Unknown);
                return null;
        }
    }

    private Formula Inline(string helperName, List<Sym> arguments, PathState path) =>
        InlineValue(helperName, arguments, path) is BoolSym truth ? truth.Formula : Formula.Name(names.Fresh("p_promise"));

    private Term InlineTerm(string helperName, List<Sym> arguments, PathState path)
    {
        if (InlineValue(helperName, arguments, path) is IntSym number)
        {
            return number.Term;
        }

        path.Note(Limits.Unknown);
        return Term.Name(names.Fresh("measure"));
    }
}
