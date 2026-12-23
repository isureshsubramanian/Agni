using System.Numerics;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed record LetGoal(CoreSet Let, Obligation Obligation);

internal sealed partial class Walker
{
    private readonly Dictionary<string, Formula> letRanges = new(StringComparer.Ordinal);

    private readonly Dictionary<string, LetForm> letForms = new(StringComparer.Ordinal);

    private readonly HashSet<Formula> letChain = new(ReferenceEqualityComparer.Instance);

    public List<LetGoal> LetGoals { get; } = [];

    public static HashSet<CoreStatement> NameableLets(CoreFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        var found = new HashSet<CoreStatement>(ReferenceEqualityComparer.Instance);
        if (function.IsLemma || function.Kind != CoreFunctionKind.Function)
        {
            return found;
        }

        var writes = new Dictionary<int, int>();
        foreach (CoreSet set in CoreWalk.Statements(function.Body).OfType<CoreSet>())
        {
            writes[set.Local.Index] = writes.GetValueOrDefault(set.Local.Index) + 1;
        }

        StraightLets(function.Body, writes, found);
        return found;
    }

    private static void StraightLets(IReadOnlyList<CoreStatement> statements, Dictionary<int, int> writes, HashSet<CoreStatement> found)
    {
        foreach (CoreStatement statement in statements)
        {
            switch (statement)
            {
                case CoreSet set when set.Local is { Kind: CoreLocalKind.Let, Type.Kind: CoreTypeKind.IntType, RangeType: null }
                    && writes.GetValueOrDefault(set.Local.Index) == 1
                    && CoreWalk.Within(set.Value).All(LinearPart):
                    found.Add(set);
                    break;
                case CoreIf choice:
                    StraightLets(choice.Then, writes, found);
                    StraightLets(choice.Else, writes, found);
                    break;
                default:
                    break;
            }
        }
    }

    private static bool LinearPart(CoreExpression expression) => expression switch
    {
        CoreRead read => read.Local.Type.Kind is CoreTypeKind.IntType or CoreTypeKind.Byte,
        CoreConstant { Value: long or byte } => true,
        CorePrimitive { Operation: CoreOperation.AddInt or CoreOperation.SubtractInt or CoreOperation.NegateInt } => true,
        CorePrimitive { Operation: CoreOperation.MultiplyInt, Arguments: [var left, var right] } => left is CoreConstant || right is CoreConstant,
        _ => false,
    };

    private Sym NameLet(CoreSet set, Sym value, PathState path)
    {
        if (value is not IntSym { Term: { IsNumber: false, Kind: not TermKind.Name } term }
            || !Mode.NamedLets.Contains(set) || twin is not null || readingTwin || ChecksTwinSafety || Proving(path) || binders.Count > 0
            || Mode.Bound > 0 || Mode.TwinListLength is not null)
        {
            return value;
        }

        LetForm? form = LetForm.Of(term, letForms);
        Term defining = form is not null && Logic.SubTerms(term).Any(t => t.Kind == TermKind.Name && letForms.ContainsKey(t.Text))
            ? form.ToTerm()
            : term;
        var sources = new List<Formula>();
        if (Interval(defining, path, sources) is not var (low, high) || low < Ranges.Smallest || high > Ranges.Largest)
        {
            return value;
        }

        Term named = Term.Name(names.Fresh(set.Local.Name));
        Formula defined = Formula.Equal(named, defining);
        Formula range = Ranges.Within(named, low, high);
        LetGoals.Add(new LetGoal(set, new Obligation(function.Name, ObligationKind.Ensures, null, null, set.Span, range, [defined, .. sources], null)));
        path.Assume(defined);
        path.Assume(range);
        letRanges[named.Text] = range;
        letChain.Add(defined);
        letChain.Add(range);
        if (form is not null)
        {
            letForms[named.Text] = form;
        }

        return new IntSym(named);
    }

    private void ChainFact(Formula fact, Term value)
    {
        if (letRanges.Count > 0 && Logic.SubTerms(value).Any(t => t.Kind == TermKind.Name && letRanges.ContainsKey(t.Text)))
        {
            letChain.Add(fact);
        }
    }

    private void PruneLetChains()
    {
        if (letChain.Count == 0)
        {
            return;
        }

        var lets = new Dictionary<Formula, List<string>>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < Found.Count; i++)
        {
            Obligation obligation = Found[i];
            if (!obligation.Assumptions.Any(letChain.Contains))
            {
                continue;
            }

            var needed = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            var byLet = new Dictionary<string, List<Formula>>(StringComparer.Ordinal);
            void Need(List<string> names)
            {
                foreach (string name in names.Where(needed.Add))
                {
                    pending.Push(name);
                }
            }

            Need(LetsOf(obligation.Goal, lets));
            foreach (Formula fact in obligation.Assumptions)
            {
                if (!letChain.Contains(fact))
                {
                    Need(LetsOf(fact, lets));
                    continue;
                }

                foreach (string name in LetsOf(fact, lets))
                {
                    if (!byLet.TryGetValue(name, out List<Formula>? facts))
                    {
                        facts = [];
                        byLet.Add(name, facts);
                    }

                    facts.Add(fact);
                }
            }

            var kept = new HashSet<Formula>(ReferenceEqualityComparer.Instance);
            while (pending.TryPop(out string? name))
            {
                foreach (Formula fact in byLet.GetValueOrDefault(name) ?? [])
                {
                    if (kept.Add(fact))
                    {
                        Need(LetsOf(fact, lets));
                    }
                }
            }

            bool Keep(Formula fact) => !letChain.Contains(fact) || kept.Contains(fact);
            Found[i] = obligation with
            {
                Assumptions = [.. obligation.Assumptions.Where(Keep)],
                Alone = obligation.Alone is null ? null : [.. obligation.Alone.Where(Keep)],
            };
        }
    }

    private List<string> LetsOf(Formula fact, Dictionary<Formula, List<string>> lets)
    {
        if (!lets.TryGetValue(fact, out List<string>? found))
        {
            found = [.. Logic.NamesOf(fact).Where(letRanges.ContainsKey).Distinct(StringComparer.Ordinal)];
            lets.Add(fact, found);
        }

        return found;
    }

    private IReadOnlyList<Formula> OverflowFacts(Term value, PathState path)
    {
        if (letRanges.Count == 0 || !Logic.SubTerms(value).Any(t => t.Kind == TermKind.Name && letRanges.ContainsKey(t.Text)))
        {
            return path.Facts;
        }

        var sources = new List<Formula>();
        return Interval(value, path, sources) is var (low, high) && low >= Ranges.Smallest && high <= Ranges.Largest
            ? sources
            : path.Facts;
    }

    private (BigInteger Low, BigInteger High)? Interval(Term term, PathState path, List<Formula> sources)
    {
        switch (term.Kind)
        {
            case TermKind.Number:
                return (term.Value, term.Value);
            case TermKind.Name:
                return NameInterval(term.Text, path, sources);
            case TermKind.Add or TermKind.Subtract:
            {
                if (Interval(term.Args[0], path, sources) is not var (a, b) || Interval(term.Args[1], path, sources) is not var (c, d))
                {
                    return null;
                }

                return term.Kind == TermKind.Add ? (a + c, b + d) : (a - d, b - c);
            }

            case TermKind.Multiply when term.Args[0].IsNumber || term.Args[1].IsNumber:
            {
                BigInteger factor = term.Args[0].IsNumber ? term.Args[0].Value : term.Args[1].Value;
                Term other = term.Args[0].IsNumber ? term.Args[1] : term.Args[0];
                if (Interval(other, path, sources) is not var (low, high))
                {
                    return null;
                }

                return factor.Sign >= 0 ? (low * factor, high * factor) : (high * factor, low * factor);
            }

            default:
                return null;
        }
    }

    private (BigInteger Low, BigInteger High)? NameInterval(string name, PathState path, List<Formula> sources)
    {
        if (letRanges.TryGetValue(name, out Formula? range))
        {
            AddSource(range, sources);
            return (range.A.Left.Value, range.B.Right.Value);
        }

        BigInteger? low = null;
        BigInteger? high = null;
        Formula? lowFact = null;
        Formula? highFact = null;
        foreach (Formula fact in path.Facts)
        {
            foreach ((BigInteger? least, BigInteger? most) in Bounds(fact, name))
            {
                if (least is { } l && (low is null || l > low))
                {
                    (low, lowFact) = (l, fact);
                }

                if (most is { } m && (high is null || m < high))
                {
                    (high, highFact) = (m, fact);
                }
            }
        }

        if (low is not { } lowest || high is not { } highest || lowest > highest)
        {
            return null;
        }

        AddSource(lowFact!, sources);
        AddSource(highFact!, sources);
        return (lowest, highest);
    }

    private static void AddSource(Formula fact, List<Formula> sources)
    {
        if (!sources.Any(s => ReferenceEquals(s, fact)))
        {
            sources.Add(fact);
        }
    }

    private static IEnumerable<(BigInteger? Least, BigInteger? Most)> Bounds(Formula fact, string name)
    {
        var pending = new Stack<Formula>();
        pending.Push(fact);
        while (pending.TryPop(out Formula? next))
        {
            switch (next.Kind)
            {
                case FormulaKind.And:
                    pending.Push(next.A);
                    pending.Push(next.B);
                    break;
                case FormulaKind.AtMost or FormulaKind.Below or FormulaKind.Equal:
                {
                    Term left = next.Left;
                    Term right = next.Right;
                    BigInteger strict = next.Kind == FormulaKind.Below ? BigInteger.One : BigInteger.Zero;
                    if (left.IsNumber && right.Kind == TermKind.Name && string.Equals(right.Text, name, StringComparison.Ordinal))
                    {
                        yield return next.Kind == FormulaKind.Equal ? (left.Value, left.Value) : (left.Value + strict, null);
                    }
                    else if (right.IsNumber && left.Kind == TermKind.Name && string.Equals(left.Text, name, StringComparison.Ordinal))
                    {
                        yield return next.Kind == FormulaKind.Equal ? (right.Value, right.Value) : (null, right.Value - strict);
                    }

                    break;
                }

                default:
                    break;
            }
        }
    }
}
